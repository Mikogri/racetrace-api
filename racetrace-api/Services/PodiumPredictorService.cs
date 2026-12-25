using System.Text.Json.Nodes;
using RaceTrace.Api.Features.Results;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Infrastructure.Calculations;
using RaceTrace.Api.Models;

namespace RaceTrace.Api.Services;

/// <summary>Produces a win forecast using only completed historical runs and available pre-final evidence.</summary>
public sealed class PodiumPredictorService
{
    private const string PredictionRoundSelect =
        "id,context_name,season_year,round_number,track_id,start_date,end_date,competition_level_id,competition_rank_id,is_season_final_round,status,"
        + "conditions(name,is_dry),tracks(id,name,venue,country_code,length_m,avg_slope),"
        + "competition_levels(id,code,name,priority)";
    private const string CalendarSelect =
        "id,season_year,start_date,track_id,competition_rank_id,is_season_final_round,status,competition_levels(code)";
    private const int ResultSize = 10;

    private readonly ISupabaseRestClient _supabase;
    private readonly DomainQueryService _domainQueries;
    private readonly PaceService _pace;
    private readonly SeasonSummaryService _seasonSummary;
    private readonly TimeProvider _timeProvider;
    private readonly CalculationProvenance? _provenance;
    private readonly PodiumPredictionOptions _options = AlgorithmConfiguration.Podium;

    public PodiumPredictorService(
        ISupabaseRestClient supabase,
        DomainQueryService domainQueries,
        PaceService pace,
        SeasonSummaryService seasonSummary,
        TimeProvider timeProvider,
        CalculationProvenance? provenance = null
    )
    {
        _supabase = supabase;
        _domainQueries = domainQueries;
        _pace = pace;
        _seasonSummary = seasonSummary;
        _timeProvider = timeProvider;
        _provenance = provenance;
    }

    public async Task<PodiumPredictionResponseDto> GetAsync(
        IQueryCollection queryString,
        CancellationToken cancellationToken
    )
    {
        var season = _seasonSummary.ReadSeason(queryString);
        var (publicCategory, categoryCode) = await _seasonSummary.ReadCategoryAsync(
            queryString,
            cancellationToken
        );
        var now = _timeProvider.GetUtcNow();
        PodiumPredictionResponseDto Response(
            JsonObject? round,
            IReadOnlyList<PodiumPredictionRiderDto> items
        ) =>
            new(
                season,
                publicCategory,
                round is null ? null : SeasonSummaryService.ToRoundDto(round, now),
                items
            )
            {
                ModelVersion = RacePredictionModel.ModelVersion,
            };

        if (IsJuniorCategory(categoryCode))
            return Response(null, []);

        var target = await LoadTargetRoundAsync(
            season,
            queryString["roundId"].FirstOrDefault(),
            cancellationToken
        );
        if (target is null)
            return Response(null, []);

        var trackId = target.String("track_id") ?? target.Object("tracks")?.String("id");
        var targetStart = RacePredictionInputs.ParseDate(target.String("start_date"));
        if (
            string.IsNullOrWhiteSpace(trackId)
            || targetStart is null
            || target.String("id") is not { } targetId
        )
            return Response(target, []);

        var targetDate = targetStart.Value;
        var todayEnd = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        if (_provenance is not null)
        {
            _provenance.ModelVersion = RacePredictionModel.ModelVersion;
            _provenance.PredictionAsOf = now;
            _provenance.HistoryCutoff = DateOnly.FromDateTime(targetDate.UtcDateTime).AddDays(-1);
            _provenance.SimulationSeed = _options.RandomSeed;
            _provenance.SimulationIterations = _options.MonteCarloIterations;
        }

        // All prior WC/WCH rounds are available to the model. Selection is based on date,
        // never the current ranking or an aggregate from the previous season.
        var categoryTask = _domainQueries.FindCategoryIdByCodeAsync(
            categoryCode,
            cancellationToken: cancellationToken
        );
        var calendarTask = _supabase.GetAsync(
            new SupabaseQuery("rounds")
                .Select(CalendarSelect)
                .Filter("season_year", "lte", season)
                .Limit(1000),
            cancellationToken: cancellationToken
        );
        await Task.WhenAll(calendarTask, categoryTask);
        var calendar = (await calendarTask)
            .Data.Where(round =>
                RacePredictionInputs.Competition(round) is "world_cup" or "world_championship"
                && !string.Equals(
                    round.String("status"),
                    "cancelled",
                    StringComparison.OrdinalIgnoreCase
                )
            )
            .ToArray();
        var roundMap = calendar
            .Where(round =>
                RacePredictionInputs.ParseDate(round.String("start_date")) is { } date
                && date < targetDate
                && date < todayEnd
            )
            .ToDictionary(round => round.String("id")!);
        roundMap[targetId] = target;
        var categoryId = await categoryTask;
        if (categoryId is null)
            return Response(target, []);

        var sessions = (
            await _supabase.GetAsync(
                new SupabaseQuery("sessions")
                    .Select(
                        "id,round_id,category_id,session_type,name,session_date,round_categories(categories(code),rounds(conditions(name),competition_levels(priority)))"
                    )
                    .In("round_id", roundMap.Keys)
                    .Filter("category_id", "eq", categoryId),
                cancellationToken: cancellationToken
            )
        ).Data;
        ResultEmbedMapping.NormalizeSessionEmbeds(sessions);
        var (historicalIds, weekendIds, cutoff) = SelectSessions(
            sessions,
            targetId,
            targetDate,
            todayEnd,
            categoryCode
        );
        var selectedSessions = sessions
            .Where(session =>
                historicalIds.Contains(session.String("id")!)
                || weekendIds.Contains(session.String("id")!)
            )
            .ToArray();
        if (selectedSessions.Length == 0)
            return Response(target, []);

        var (bundle, observations) = await ReadPredictionInputsAsync(
            selectedSessions,
            categoryCode,
            cancellationToken
        );
        cancellationToken.ThrowIfCancellationRequested();
        var history = RacePredictionInputs.BuildRuns(
            bundle,
            observations,
            roundMap,
            categoryCode,
            historicalIds
        );
        var weekend = RacePredictionInputs.BuildRuns(
            bundle,
            observations,
            roundMap,
            categoryCode,
            weekendIds
        );
        var condition = RacePredictionInputs.KnownCondition(
            selectedSessions,
            bundle.Results.Where(result => weekendIds.Contains(result.String("session_id")!))
        );
        if (weekend.Count == 0)
            cutoff = targetDate;
        var wch = RacePredictionInputs.Competition(target) == "world_championship";
        var standings = new Dictionary<string, double>();
        var remainingCup = calendar
            .Where(round =>
                round.Int("season_year") == season
                && RacePredictionInputs.Competition(round) == "world_cup"
                && RacePredictionInputs.ParseDate(round.String("start_date")) >= targetDate
            )
            .ToArray();
        double remainingPoints = 0;
        // The women's validated variant does not use this context. For men it matters only
        // inside the last three World Cup rounds, with a genuine current-season points battle.
        if (
            RacePredictionInputs.Competition(target) == "world_cup"
            && RacePredictionModel.VariantForCategory(categoryCode)
                == RacePredictionVariant.ContextTrackHeavy
            && remainingCup.Length is > 0 and <= 3
        )
        {
            var cupSessionIds = selectedSessions
                .Where(session =>
                    historicalIds.Contains(session.String("id")!)
                    && roundMap.TryGetValue(RacePredictionInputs.RoundId(session), out var round)
                    && round.Int("season_year") == season
                    && RacePredictionInputs.Competition(round) == "world_cup"
                )
                .Select(session => session.String("id")!)
                .ToHashSet();
            standings = bundle
                .Results.Where(row =>
                    cupSessionIds.Contains(row.String("session_id")!)
                    && row.String("rider_id") is not null
                )
                .GroupBy(row => row.String("rider_id")!)
                .ToDictionary(
                    group => group.Key,
                    group =>
                        group.Sum(row =>
                            (double)bundle.PointsByResultId.GetValueOrDefault(row.String("id")!)
                        )
                );
            if (standings.Count >= 2)
            {
                var systems = (
                    await _supabase.GetAsync(
                        new SupabaseQuery("points_systems")
                            .Select(RacePredictionInputs.PointsSelect)
                            .Filter("discipline", "eq", "DHI")
                            .Filter("category_id", "eq", categoryId)
                            .Filter("valid_from_season", "lte", season)
                            .Filter("valid_to_season", "gte", season),
                        cancellationToken: cancellationToken
                    )
                ).Data;
                remainingPoints = remainingCup.Sum(round =>
                    RacePredictionInputs.MaximumPoints(
                        systems,
                        season,
                        categoryCode,
                        round.String("competition_rank_id"),
                        round.Bool("is_season_final_round") == true
                    )
                );
            }
        }

        var field = RacePredictionModel.BuildField(
            categoryCode,
            history,
            weekend,
            targetDate,
            cutoff,
            trackId,
            condition,
            wch,
            standings,
            remainingPoints,
            remainingCup.Length
        );
        var simulation = RacePredictionModel.Simulate(
            field,
            _options.MonteCarloIterations,
            _options.RandomSeed,
            cancellationToken
        );
        var dates = selectedSessions.ToDictionary(
            session => session.String("id")!,
            session => RacePredictionInputs.SessionDate(session)
        );
        var identities = bundle
            .Results.Where(row =>
                dates.ContainsKey(row.String("session_id")!) && row.String("rider_id") is not null
            )
            .GroupBy(row => row.String("rider_id")!)
            .ToDictionary(
                group => group.Key,
                group =>
                    group
                        .OrderByDescending(row => dates[row.String("session_id")!])
                        .ThenByDescending(row => row.String("id"), StringComparer.OrdinalIgnoreCase)
                        .First()
            );

        var items = field
            .Select((distribution, i) => (Distribution: distribution, Simulation: simulation[i]))
            .OrderByDescending(value => value.Simulation.WinProbability)
            .ThenByDescending(value => value.Distribution.Potential)
            .ThenBy(value => value.Distribution.RiderId)
            .Take(ResultSize)
            .Select(
                (value, index) =>
                {
                    var candidate = value.Distribution;
                    var result = value.Simulation;
                    var identity = identities.GetValueOrDefault(candidate.RiderId);
                    var rider = identity?.Object("riders") ?? new JsonObject();
                    var team = identity?.Object("teams");
                    return new PodiumPredictionRiderDto(
                        index + 1,
                        PublicDtoMapping.Long(candidate.RiderId),
                        rider.DisplayName(),
                        rider.String("nation"),
                        PublicDtoMapping.NullableLong(team?.String("id")),
                        team?.String("name"),
                        Percent(result.PodiumProbability),
                        Rounded(candidate.Potential),
                        null,
                        candidate.TrackPace is { } pace ? Rounded(pace) : null,
                        null,
                        Percent(candidate.EvidenceConfidence)
                    )
                    {
                        Potential = Rounded(candidate.Potential),
                        Risk = Percent(candidate.Risk),
                        DnfProbability = Percent(candidate.DnfProbability),
                        WinProbability = Percent(result.WinProbability),
                        Top5Probability = Percent(result.Top5Probability),
                        ExpectedPosition = Rounded(result.ExpectedPosition),
                        ExpectedPerformance = Rounded(candidate.Potential),
                        PerformanceUncertainty = Rounded(candidate.Variation),
                        IncidentProbability = Percent(candidate.IncidentProbability),
                        Context = new PodiumPredictionContextDto(
                            Rounded(candidate.TrackAdjustment),
                            Rounded(candidate.ConditionsAdjustment),
                            Rounded(candidate.RecentForm),
                            Rounded(candidate.TitlePressure),
                            0
                        ),
                    };
                }
            )
            .ToArray();
        return Response(target, items);
    }

    /// <summary>Excludes the target final, later sessions and undated data even for historical round links.</summary>
    internal static (
        HashSet<string> History,
        HashSet<string> Weekend,
        DateTimeOffset Cutoff
    ) SelectSessions(
        IReadOnlyList<JsonObject> sessions,
        string targetId,
        DateTimeOffset targetStart,
        DateTimeOffset todayEnd,
        string category
    )
    {
        var categorySessions = sessions
            .Where(session =>
                RacePredictionInputs.Category(session) == category
                && RacePredictionInputs.SessionDate(session).HasValue
                && session.String("id") is not null
            )
            .ToArray();
        var finalSession = categorySessions
            .Where(session =>
                RacePredictionInputs.RoundId(session) == targetId
                && RacePredictionInputs.Stage(session) == PaceSessionType.Final
            )
            .OrderBy(RacePredictionInputs.SessionDate)
            .ThenBy(RacePredictionInputs.SessionOrder)
            .FirstOrDefault();
        var finalDate = finalSession is null
            ? null
            : RacePredictionInputs.SessionDate(finalSession);
        var cutoff =
            finalDate.HasValue && finalDate.Value.AddDays(1) < todayEnd
                ? finalDate.Value.AddDays(1)
                : todayEnd;
        var weights = new SessionWeightOptions();
        var eligible = categorySessions.Where(session =>
            weights.GetWeight(RacePredictionInputs.Stage(session)) > 0
        );
        var history = eligible
            .Where(session =>
                RacePredictionInputs.RoundId(session) != targetId
                && RacePredictionInputs.SessionDate(session) < targetStart
                && RacePredictionInputs.SessionDate(session) < todayEnd
            )
            .Select(session => session.String("id")!)
            .ToHashSet();
        var weekend = eligible
            .Where(session =>
                RacePredictionInputs.RoundId(session) == targetId
                && RacePredictionInputs.Stage(session) != PaceSessionType.Final
                && RacePredictionInputs.SessionDate(session) < cutoff
                && (
                    !finalDate.HasValue
                    || RacePredictionInputs.SessionDate(session) < finalDate
                    || RacePredictionInputs.SessionDate(session) == finalDate
                        && RacePredictionInputs.SessionOrder(session)
                            < RacePredictionInputs.SessionOrder(finalSession!)
                )
            )
            .Select(session => session.String("id")!)
            .ToHashSet();
        return (history, weekend, cutoff);
    }

    private static decimal Rounded(double value) =>
        Math.Round((decimal)value, 2, MidpointRounding.AwayFromZero);

    private static decimal Percent(double probability) => Rounded(100 * probability);

    // A session must use one complete field. Only uncached sessions need raw results and splits.
    private async Task<(
        RankingDataBundle Data,
        IReadOnlyList<RiderSessionPaceObservation> Observations
    )> ReadPredictionInputsAsync(
        JsonObject[] selectedSessions,
        string categoryCode,
        CancellationToken cancellationToken
    )
    {
        var packages = await _domainQueries.GetRankingPreaggregatesAsync(
            selectedSessions,
            includeSplits: false,
            allowPartial: true,
            cancellationToken: cancellationToken
        );
        if (packages is null)
        {
            var source = await ReadRawAsync(selectedSessions);
            return (source, _pace.CalculateSessionPaceObservations(source));
        }
        // A DNF can carry an incident even if it has no numeric Pace.
        var observations = _pace.CalculateSessionPaceObservations(
            packages.PaceSessions,
            includeUnscored: true
        );
        var bundle = packages.Data with { Sessions = selectedSessions };
        var available = packages.Data.Sessions.Select(row => row.String("id")!).ToHashSet();
        var missing = selectedSessions
            .Where(row => !available.Contains(row.String("id")!))
            .ToArray();
        if (missing.Length == 0)
            return (bundle, observations);
        var fallback = await ReadRawAsync(missing);
        return (
            bundle with
            {
                Results = [.. bundle.Results, .. fallback.Results],
                PointsByResultId = bundle
                    .PointsByResultId.Concat(fallback.PointsByResultId)
                    .ToDictionary(),
            },
            [.. observations, .. _pace.CalculateSessionPaceObservations(fallback)]
        );

        async Task<RankingDataBundle> ReadRawAsync(JsonObject[] missing)
        {
            var context = new RiderMetricsContext(
                null,
                categoryCode,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null
            )
            {
                CategoryCodes = [categoryCode],
            };
            var source = await _domainQueries.GetRankingDataAsync(
                context,
                resolvedSessionIds: missing.Select(session => session.String("id")!),
                cancellationToken: cancellationToken
            );
            return source with { Sessions = missing };
        }
    }

    internal static bool IsJuniorCategory(string categoryCode) =>
        string.Equals(categoryCode, "JM", StringComparison.OrdinalIgnoreCase)
        || string.Equals(categoryCode, "JW", StringComparison.OrdinalIgnoreCase);

    private async Task<JsonObject?> LoadNextRoundAsync(
        int season,
        CancellationToken cancellationToken
    )
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var response = await _supabase.GetAsync(
            new SupabaseQuery("rounds")
                .Select(PredictionRoundSelect)
                .Filter("season_year", "eq", season)
                .Filter("end_date", "gte", today)
                .Add("order", "start_date.asc.nullslast,id.asc")
                .Limit(1),
            cancellationToken: cancellationToken
        );
        var round = response.Data.FirstOrDefault();
        if (round is not null)
        {
            ResultEmbedMapping.NormalizeRoundEmbed(round);
        }

        return round;
    }

    private async Task<JsonObject?> LoadTargetRoundAsync(
        int season,
        string? roundId,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrWhiteSpace(roundId))
        {
            return await LoadNextRoundAsync(season, cancellationToken);
        }

        if (!long.TryParse(roundId, out var parsedRoundId) || parsedRoundId <= 0)
        {
            throw new ApiException(
                StatusCodes.Status400BadRequest,
                "INVALID_QUERY",
                "roundId must be a positive integer."
            );
        }

        var round = await _supabase.GetSingleAsync(
            new SupabaseQuery("rounds")
                .Select(PredictionRoundSelect)
                .Filter("id", "eq", parsedRoundId)
                .Filter("season_year", "eq", season),
            cancellationToken: cancellationToken
        );
        if (round is not null)
        {
            ResultEmbedMapping.NormalizeRoundEmbed(round);
        }

        return round;
    }
}

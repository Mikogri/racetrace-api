using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using RaceTrace.Api.Configuration;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Models;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.PodiumBacktest;

internal sealed record ModelRaceResult(
    int Year,
    string RoundId,
    string Venue,
    string Category,
    bool Wch,
    string Phase,
    string Model,
    string Winner,
    string? Favorite,
    RaceWinScore Score,
    IReadOnlyList<WinPrediction> Predictions,
    IReadOnlyList<PredictionDistribution>? Distributions = null
);

internal static class RaceWinBacktest
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    public static async Task RunAsync(string[] args)
    {
        string Arg(string key, string fallback) =>
            Array.IndexOf(args, key) is var i && i >= 0 ? args[i + 1] : fallback;
        var api = Path.GetFullPath(Arg("--api", "racetrace-api"));
        var output = Path.GetFullPath(Arg("--output", "artifacts/race-win-experiment"));
        var iterations = int.Parse(Arg("--iterations", "20000"));
        var seed = int.Parse(Arg("--seed", "20260824"));
        var resultName = Arg("--result-name", "results.json");
        var selectedModels = Arg("--models", "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Enabled(string name) => selectedModels.Count == 0 || selectedModels.Contains(name);
        if (iterations <= 0)
            throw new ArgumentOutOfRangeException(nameof(iterations));
        var config = JsonNode.Parse(
            await File.ReadAllTextAsync(Path.Combine(api, "appsettings.Development.json"))
        )!;
        Directory.CreateDirectory(output);
        using var http = new HttpClient(
            new ReadOnlyCacheHandler(Path.Combine(output, "cache"), args.Contains("--offline"))
        )
        {
            Timeout = TimeSpan.FromMinutes(3),
        };
        var client = new SupabaseRestClient(
            http,
            Options.Create(config["Supabase"]!.Deserialize<SupabaseOptions>()!)
        );
        var domain = new DomainQueryService(client);
        var pace = new PaceService(client);
        var metrics = new MetricsService(domain, pace);
        if (args.Contains("--check-service"))
        {
            var clock = new ForecastClock(
                DateTimeOffset.Parse(Arg("--as-of", DateTimeOffset.UtcNow.ToString("O")))
            );
            var service = new PodiumPredictorService(
                client,
                domain,
                pace,
                new SeasonSummaryService(
                    client,
                    new QueryValidationService(),
                    domain,
                    null!,
                    clock
                ),
                clock
            );
            foreach (var category in new[] { "EM", "EW" })
            {
                var query = new Dictionary<string, StringValues>
                {
                    ["season"] = Arg("--season", "2027"),
                    ["category"] = category,
                };
                if (args.Contains("--round"))
                    query["roundId"] = Arg("--round", "");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var result = await service.GetAsync(
                    new QueryCollection(query),
                    CancellationToken.None
                );
                Console.WriteLine(
                    $"{category}: {watch.Elapsed.TotalSeconds:F2}s, {result.Items.Count} riders."
                );
                await File.WriteAllTextAsync(
                    Path.Combine(output, $"{resultName}-{category}.json"),
                    JsonSerializer.Serialize(result, Json)
                );
            }
            return;
        }
        var rounds = (
            await client.GetAsync(
                new SupabaseQuery("rounds")
                    .Select(
                        "id,season_year,round_number,start_date,end_date,status,is_season_final_round,track_id,competition_rank_id,competition_levels(id,code),tracks(id,name,venue,length_m,avg_slope)"
                    )
                    .Filter("season_year", "gte", 2021)
                    .Filter("season_year", "lte", 2026)
                    .Order("start_date", false)
                    .Limit(1000)
            )
        ).Data;
        var calendar = rounds
            .Where(round =>
                round.Object("competition_levels")?.String("code")
                    is "world_cup"
                        or "world_championship"
            )
            .ToArray();
        var systems = (
            await client.GetAsync(
                new SupabaseQuery("points_systems")
                    .Select(
                        args.Contains("--legacy-points-snapshot")
                            ? RacePredictionInputs.PointsSelect.Replace(
                                ",season_final_points",
                                "",
                                StringComparison.Ordinal
                            )
                            : RacePredictionInputs.PointsSelect
                    )
                    .Filter("discipline", "eq", "DHI")
                    .Limit(1000)
            )
        ).Data;
        var history = new List<HistoricalRound>();
        foreach (var round in calendar)
        {
            var context = HistoricalData.Context(round.String("id"));
            var sessions = await domain.GetMatchingSessionsAsync(context);
            if (sessions.Count == 0)
            {
                Console.WriteLine($"No sessions: {round.String("id")}");
                continue;
            }
            var data = await domain.GetRankingDataAsync(
                context,
                resolvedSessionIds: sessions.Select(session => session.String("id")!)
            );
            // Compact ranking rows intentionally omit several details used by the predictor. Restore them from
            // the authoritative session read and points map, not from target outcome data.
            var sessionMap = sessions.ToDictionary(session => session.String("id")!);
            foreach (var result in data.Results.Concat(data.FieldResults))
            {
                if (sessionMap.TryGetValue(result.String("session_id") ?? "", out var session))
                    result["sessions"] = session.DeepClone();
                if (data.PointsByResultId.TryGetValue(result.String("id") ?? "", out var points))
                    result["result_points"] = new JsonArray(
                        new JsonObject { ["points_awarded"] = points }
                    );
            }
            data = data with { Sessions = sessions };
            if (data.Results.Count == 0)
            {
                Console.WriteLine($"No results: {round.String("id")}");
                continue;
            }
            history.Add(
                new HistoricalRound(round, data, pace.CalculateSessionPaceObservations(data))
            );
            Console.WriteLine(
                $"Loaded {round.Int("season_year")} / {round.String("id")} / {round.Object("tracks")?.String("venue")}: {data.Results.Count} results, {data.Splits.Count} splits."
            );
        }

        if (args.Contains("--download-only"))
            return;
        var metricCache =
            new Dictionary<string, IReadOnlyDictionary<string, RiderPerformanceMetricValues>>();
        async Task<IReadOnlyDictionary<string, RiderPerformanceMetricValues>> Calculate(
            RankingDataBundle data
        )
        {
            var key = string.Join(
                ",",
                data.Sessions.Select(session => session.String("id")).Order()
            );
            if (!metricCache.TryGetValue(key, out var map))
            {
                map = await metrics.CalculatePerformanceByRiderAsync(
                    data.Results,
                    HistoricalData.Context(),
                    resultsContainFullField: true,
                    availableSessions: data.Sessions,
                    suppliedSplits: data.Splits,
                    suppliedFieldResults: data.FieldResults
                );
                metricCache.Add(key, map);
            }
            return map;
        }

        var reports = new List<ModelRaceResult>();
        foreach (var target in history.OrderBy(round => round.Start))
        foreach (var category in new[] { "EM", "EW" })
        {
            var finalSessions = target
                .Data.Sessions.Where(session =>
                    HistoricalData.Category(session) == category
                    && Stage(session) == PaceSessionType.Final
                )
                .ToArray();
            if (finalSessions.Length != 1)
            {
                Console.WriteLine(
                    $"SKIP {target.Id}/{category}: final session count {finalSessions.Length}"
                );
                continue;
            }
            var final = finalSessions[0];
            var finalResults = target
                .Data.Results.Where(row => row.String("session_id") == final.String("id"))
                .ToArray();
            var actual = finalResults
                .GroupBy(row => row.String("rider_id")!)
                .ToDictionary(
                    group => group.Key,
                    group =>
                        group
                            .Where(Classified)
                            .Select(row => row.Int("position")!.Value)
                            .DefaultIfEmpty(int.MaxValue)
                            .Min()
                );
            if (
                new[] { 1, 2, 3 }.Any(position =>
                    actual.Values.Count(value => value == position) != 1
                )
            )
            {
                Console.WriteLine($"SKIP {target.Id}/{category}: no complete podium");
                continue;
            }
            var names = history
                .Where(round => round.Start <= target.Start)
                .SelectMany(round => round.Data.Results)
                .Where(row => row.Object("riders") is not null)
                .GroupBy(row => row.String("rider_id")!)
                .ToDictionary(
                    group => group.Key,
                    group => group.Last().Object("riders")!.DisplayName()
                );
            var actualWinner = actual.Single(pair => pair.Value == 1).Key;
            var past = history.Where(round => round.Start < target.Start).ToArray();
            var all = HistoricalData.Combine(past, category, target.Start);
            var current = HistoricalData.Combine(
                past.Where(round => round.Year == target.Year),
                category,
                target.Start
            );
            var previous = HistoricalData.Combine(
                past.Where(round => round.Year == target.Year - 1),
                category,
                target.Start
            );
            var currentMetrics = await Calculate(current);
            var previousMetrics = await Calculate(previous);
            var historical = current.Results.Concat(previous.Results).ToArray();
            var trackMetrics = new Dictionary<string, RiderPerformanceMetricValues>();
            foreach (
                var old in past.Where(round =>
                        round.TrackId == target.TrackId && round.Year >= target.Year - 2
                    )
                    .OrderBy(round => round.Start)
            )
            foreach (
                var pair in await Calculate(HistoricalData.Combine([old], category, target.Start))
            )
                trackMetrics[pair.Key] = pair.Value;

            // Per-run observations always use the full, independent session field from the real Pace calculator.
            var allRuns = BuildRuns(
                past,
                category,
                all.Sessions.Select(session => session.String("id")!).ToHashSet()
            );
            var finals = allRuns
                .Values.SelectMany(value => value)
                .Where(run => run.Final && !run.Excluded)
                .ToArray();
            var incidentPrior =
                (finals.Count(run => run.Incident && !run.Dnf) + 8 * .08) / (finals.Length + 8);
            var dnfPrior = (finals.Count(run => run.Dnf) + 8 * .03) / (finals.Length + 8);
            var finalDate = HistoricalData.SessionDate(final);
            // Share the production cutoff and chronology, including same-day Q1/Q2.
            var (_, weekendIds, _) = PodiumPredictorService.SelectSessions(
                target.Data.Sessions,
                target.Id,
                target.Start,
                finalDate.AddDays(1),
                category
            );
            var weekendData = target
                .Data.Results.Where(row => weekendIds.Contains(row.String("session_id")!))
                .ToArray();
            var weekendRuns = BuildRuns([target], category, weekendIds);
            var weekendCondition = RacePredictionInputs.KnownCondition(
                target.Data.Sessions,
                weekendData
            );
            var wch = !target.WorldCup;
            var remaining = calendar.Count(round =>
                round.Int("season_year") == target.Year && Start(round) >= target.Start
            );
            var remainingCup = calendar
                .Where(round =>
                    round.Int("season_year") == target.Year
                    && Start(round) >= target.Start
                    && round.Object("competition_levels")?.String("code") == "world_cup"
                )
                .ToArray();
            var cupRounds = past.Where(round => round.WorldCup && round.Year == target.Year)
                .ToArray();
            var cup = HistoricalData.Combine(cupRounds, category, target.Start);
            var pointsByRider = cup
                .Results.GroupBy(row => row.String("rider_id")!)
                .ToDictionary(
                    group => group.Key,
                    group =>
                        group.Sum(row =>
                            (double)cup.PointsByResultId.GetValueOrDefault(row.String("id")!)
                        )
                );
            var remainingPoints = remainingCup.Sum(round =>
                RacePredictionInputs.MaximumPoints(
                    systems,
                    target.Year,
                    category,
                    round.String("competition_rank_id"),
                    round.Bool("is_season_final_round") == true
                )
            );

            foreach (var phase in new[] { "pre-weekend", "pre-final" })
            {
                var inWeekend = phase == "pre-final";
                var availableWeekend = inWeekend ? weekendData : [];
                var knownCondition = inWeekend ? weekendCondition : null;
                var cutoff = inWeekend ? finalDate.AddDays(1) : target.Start;
                var options = new PodiumPredictionOptions
                {
                    MonteCarloIterations = iterations,
                    RandomSeed = seed,
                };
                var builder = new PodiumPredictionFeatureBuilder(options);
                void Save(
                    string model,
                    IReadOnlyList<WinPrediction> predictions,
                    IReadOnlyList<PredictionDistribution>? distributions = null
                )
                {
                    if (!Enabled(model))
                        return;
                    var score = RaceWinEvaluation.Score(predictions, actual);
                    var favorite = predictions
                        .OrderByDescending(row => row.WinProbability)
                        .ThenBy(row => row.RiderId)
                        .FirstOrDefault();
                    reports.Add(
                        new(
                            target.Year,
                            target.Id,
                            target.Venue,
                            category,
                            wch,
                            phase,
                            model,
                            names.GetValueOrDefault(actualWinner, actualWinner),
                            favorite is null
                                ? null
                                : names.GetValueOrDefault(favorite.RiderId, favorite.RiderId),
                            score,
                            predictions,
                            distributions
                        )
                    );
                }
                IReadOnlyList<WinPrediction> Baseline(bool preseasonFallback)
                {
                    var preseason =
                        preseasonFallback
                        && !currentMetrics.Values.Any(value => value.PaceConfidence >= 35);
                    var candidates = (preseason ? previousMetrics : currentMetrics)
                        .Where(pair => pair.Value.PaceConfidence >= 35)
                        .Select(pair =>
                        {
                            var rider = historical
                                .LastOrDefault(row => row.String("rider_id") == pair.Key)
                                ?.Object("riders");
                            var junior = RiderCategoryResolver.WasJuniorInSeason(
                                PublicDtoMapping.Date(rider?.String("birth_date")),
                                target.Year - 1
                            );
                            var feature = builder.Build(
                                pair.Key,
                                pair.Value,
                                junior ? null : previousMetrics.GetValueOrDefault(pair.Key),
                                junior ? null : trackMetrics.GetValueOrDefault(pair.Key),
                                historical,
                                availableWeekend,
                                knownCondition,
                                wch,
                                Math.Max(1, remaining),
                                target.Year - 1
                            );
                            return preseason
                                ? feature with
                                {
                                    CurrentRating = null,
                                    TitleLeverage = 0,
                                }
                                : feature;
                        })
                        .OrderByDescending(feature => feature.Rating)
                        .ThenByDescending(feature => feature.Confidence)
                        .ThenBy(feature => feature.RiderId)
                        .Take(30)
                        .ToArray();
                    var simulation = new MonteCarloRaceSimulator(options).Simulate(
                        new PodiumPredictionCalibration(options).Calculate(candidates, wch)
                    );
                    return candidates
                        .Select(
                            (candidate, index) =>
                                new WinPrediction(
                                    candidate.RiderId,
                                    simulation[index].WinProbability,
                                    simulation[index].PodiumProbability
                                )
                        )
                        .ToArray();
                }
                var baseline = Baseline(false);
                Save("production", baseline);
                Save("production+preseason", baseline.Count > 0 ? baseline : Baseline(true));
                if (Enabled("category-profile"))
                {
                    var field = RacePredictionModel.BuildField(
                        category,
                        allRuns,
                        inWeekend ? weekendRuns : new Dictionary<string, PredictionRun[]>(),
                        target.Start,
                        cutoff,
                        target.TrackId,
                        knownCondition,
                        wch,
                        pointsByRider,
                        remainingPoints,
                        remainingCup.Length
                    );
                    Save(
                        "category-profile",
                        RacePredictionModel.Simulate(field, iterations, seed),
                        field
                    );
                }
                var ids = allRuns
                    .Where(pair =>
                        pair.Value.Any(run =>
                            !run.Excluded
                            && run.Pace.HasValue
                            && (target.Start - run.Date).TotalDays <= 550
                        )
                    )
                    .Select(pair => pair.Key)
                    .Concat(
                        inWeekend
                            ? weekendRuns
                                .Where(pair =>
                                    pair.Value.Any(run => !run.Excluded && run.Pace.HasValue)
                                )
                                .Select(pair => pair.Key)
                            : []
                    )
                    .Distinct()
                    .Order()
                    .ToArray();
                PredictionDistribution Fit(string id, RacePredictionVariant variant)
                {
                    var pressure =
                        !wch && remainingPoints > 0
                            ? RacePredictionInputs.TitlePressure(
                                id,
                                pointsByRider,
                                remainingPoints,
                                remainingCup.Length
                            )
                            : 0;
                    return RacePredictionModel.Fit(
                        id,
                        allRuns.GetValueOrDefault(id) ?? [],
                        cutoff,
                        target.TrackId,
                        knownCondition,
                        wch,
                        pressure,
                        variant,
                        inWeekend ? weekendRuns.GetValueOrDefault(id) ?? [] : [],
                        incidentPrior,
                        dnfPrior
                    );
                }
                // Compare all experimental models on one identical 30-rider cohort, selected exclusively by Potential.
                // All future results, including the actual finalists, enter evaluation only.
                var cohort = ids.Select(id => Fit(id, RacePredictionVariant.TrackRisk))
                    .OrderByDescending(row => row.Potential)
                    .ThenBy(row => row.RiderId)
                    .Take(30)
                    .Select(row => row.RiderId)
                    .ToArray();
                foreach (var variant in Enum.GetValues<RacePredictionVariant>())
                {
                    if (!Enabled(variant.ToString()))
                        continue;
                    var distributions = cohort.Select(id => Fit(id, variant)).ToArray();
                    Save(
                        variant.ToString(),
                        RacePredictionModel.Simulate(distributions, iterations, seed),
                        distributions
                    );
                }
                // Only observed pre-final participation, never the final roster, is allowed here.
                var observedRoster = weekendRuns
                    .Where(pair => pair.Value.Any(run => !run.Excluded))
                    .Select(pair => pair.Key)
                    .ToHashSet();
                var rosterIds =
                    inWeekend && observedRoster.Count >= 5
                        ? ids.Where(observedRoster.Contains).ToArray()
                        : ids;
                var roster = rosterIds
                    .Select(id => Fit(id, RacePredictionVariant.TrackRisk))
                    .OrderByDescending(row => row.Potential)
                    .ThenBy(row => row.RiderId)
                    .Take(30)
                    .Select(row => row.RiderId)
                    .ToArray();
                foreach (
                    var variant in new[]
                    {
                        RacePredictionVariant.ContextRisk,
                        RacePredictionVariant.WeekendHeavy,
                    }
                )
                {
                    if (!Enabled($"Roster-{variant}"))
                        continue;
                    var distributions = roster.Select(id => Fit(id, variant)).ToArray();
                    Save(
                        $"Roster-{variant}",
                        RacePredictionModel.Simulate(distributions, iterations, seed),
                        distributions
                    );
                }
                // Exact same candidate cohort as production: isolates model quality from candidate selection.
                if (baseline.Count > 0 && Enabled("ContextRisk-same-field"))
                {
                    var distributions = baseline
                        .Select(row => Fit(row.RiderId, RacePredictionVariant.ContextRisk))
                        .ToArray();
                    Save(
                        "ContextRisk-same-field",
                        RacePredictionModel.Simulate(distributions, iterations, seed),
                        distributions
                    );
                }
                if (
                    inWeekend
                    && weekendData.Length > 0
                    && (Enabled("last-qualifier") || Enabled("main-qualifier"))
                )
                {
                    var latestSession = target
                        .Data.Sessions.Where(session =>
                            weekendIds.Contains(session.String("id")!)
                            && Stage(session)
                                is PaceSessionType.SemiFinal
                                    or PaceSessionType.Qualifying
                                    or PaceSessionType.Qualifying1
                                    or PaceSessionType.Qualifying2
                        )
                        .OrderByDescending(HistoricalData.SessionDate)
                        .ThenByDescending(session =>
                            Stage(session) switch
                            {
                                PaceSessionType.SemiFinal => 3,
                                PaceSessionType.Qualifying2 => 2,
                                _ => 1,
                            }
                        )
                        .FirstOrDefault();
                    // Q2 is a second chance for riders outside Q1's automatic qualifiers.
                    // The strongest naive comparison therefore uses the main qualification (or semi-final).
                    var main = target
                        .Data.Sessions.Where(session =>
                            weekendIds.Contains(session.String("id")!)
                            && Stage(session)
                                is PaceSessionType.SemiFinal
                                    or PaceSessionType.Qualifying
                                    or PaceSessionType.Qualifying1
                        )
                        .OrderByDescending(session => Stage(session) == PaceSessionType.SemiFinal)
                        .ThenByDescending(HistoricalData.SessionDate)
                        .FirstOrDefault();
                    foreach (
                        var (session, model) in new[]
                        {
                            (latestSession, "last-qualifier"),
                            (main, "main-qualifier"),
                        }
                    )
                    {
                        if (session is null || !Enabled(model))
                            continue;
                        var rows = weekendData
                            .Where(row =>
                                row.String("session_id") == session.String("id") && Classified(row)
                            )
                            .OrderBy(row => row.Int("position"))
                            .ToArray();
                        if (rows.Length > 0)
                        {
                            var probs = rows.Select((row, i) => Math.Exp(-i * .22)).ToArray();
                            var sum = probs.Sum();
                            Save(
                                model,
                                rows.Select(
                                        (row, i) =>
                                            new WinPrediction(
                                                row.String("rider_id")!,
                                                probs[i] / sum,
                                                0
                                            )
                                    )
                                    .ToArray()
                            );
                        }
                    }
                }
                Console.WriteLine(
                    $"Tested {target.Year} {target.Venue} {category} {phase}: {baseline.Count} baseline / {cohort.Length} experimental candidates; winner {names.GetValueOrDefault(actualWinner, actualWinner)}."
                );
            }
        }
        await File.WriteAllTextAsync(
            Path.Combine(output, resultName),
            JsonSerializer.Serialize(reports, Json)
        );
        Console.WriteLine(
            $"Saved {reports.Count} model-races; {reports.Select(row => (row.RoundId, row.Category)).Distinct().Count()} finals."
        );
    }

    private static DateTimeOffset Start(JsonObject round) =>
        RacePredictionInputs.ParseDate(round.String("start_date"))!.Value;

    private sealed class ForecastClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PaceSessionType Stage(JsonObject session) =>
        PaceService.ParseSessionType(session.String("session_type"), session.String("name"));

    private static bool Classified(JsonObject row) =>
        row.Int("position") is > 0
        && row.String("status")?.ToUpperInvariant() is not ("DNS" or "DNF" or "DSQ");

    private static Dictionary<string, PredictionRun[]> BuildRuns(
        IEnumerable<HistoricalRound> rounds,
        string category,
        HashSet<string> ids
    ) =>
        rounds
            .SelectMany(round =>
                RacePredictionInputs.BuildRuns(
                    round.Data,
                    round.Observations,
                    new Dictionary<string, JsonObject> { [round.Id] = round.Round },
                    category,
                    ids
                )
            )
            .GroupBy(pair => pair.Key)
            .ToDictionary(
                group => group.Key,
                group => group.SelectMany(pair => pair.Value).ToArray()
            );
}

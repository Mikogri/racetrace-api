using System.Text.Json.Nodes;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Features.SeasonInsights;

public sealed record InsightRound(
    long Id,
    int? Number,
    string? Venue,
    string? CountryCode,
    string? StartDate,
    string? LevelId,
    string? LevelCode,
    string? LevelName,
    string? RankId,
    bool IsSeasonFinal
);

/// <summary>A session with its public type code (`final`, `qualifying_2`, …).</summary>
public sealed record InsightSession(long Id, long RoundId, string Type, string? Date);

public sealed record InsightResult(
    long Id,
    long SessionId,
    long RiderId,
    string Name,
    string? CountryCode,
    int? Position,
    int? RaceTimeMs,
    string? Status,
    bool? Classified,
    IReadOnlyDictionary<int, int> Splits,
    IReadOnlyList<InsightPoints> Points
);

public sealed record InsightPoints(long SystemId, decimal Points);

/// <summary>A points system: the rounds it covers (by level and rank) and its scoring stages.</summary>
public sealed record InsightSystem(
    long Id,
    string? LevelId,
    string? RankId,
    string? LevelCode,
    string? LevelName,
    IReadOnlyList<InsightStage> Stages
);

/// <summary>A scoring stage, keyed by public session type, with the most points it awards.</summary>
public sealed record InsightStage(
    string Type,
    bool Awards,
    bool AwardsOnSeasonFinal,
    decimal MaxPoints,
    decimal MaxSeasonFinalPoints
);

/// <summary>Pure calculations behind <see cref="SeasonInsightsDto"/>.</summary>
public static class SeasonInsightsCalculator
{
    private const int MinimumSectorRiders = 5;
    private const int ChampionshipRiders = 10;
    private const int PeakRiders = 80;

    private static readonly Dictionary<string, (int Stage, string Label)> PreFinalStages = new()
    {
        ["semi_final"] = (4, "Semi"),
        ["qualifying_2"] = (3, "Q2"),
        ["qualifying_1"] = (2, "Q1"),
        ["qualifying"] = (2, "Quali"),
        ["seeding"] = (1, "Seeding"),
    };

    private static readonly Dictionary<string, string> SessionLabels = new()
    {
        ["final"] = "Final",
        ["semi_final"] = "Semi Final",
        ["qualifying_2"] = "Qualifying 2",
        ["qualifying_1"] = "Qualifying 1",
        ["qualifying"] = "Qualifying",
        ["seeding"] = "Seeding",
    };

    public static SeasonInsightsDto Calculate(
        int season,
        string category,
        IReadOnlyList<InsightRound> rounds,
        IReadOnlyList<InsightSession> sessions,
        IReadOnlyList<InsightResult> results,
        IReadOnlyList<InsightSystem> systems
    )
    {
        var resultsBySession = results.ToLookup(result => result.SessionId);
        var finals = sessions
            .Where(session => session.Type == "final")
            .GroupBy(session => session.RoundId)
            .ToDictionary(group => group.Key, group => group.First());
        var finalResults = finals.ToDictionary(
            pair => pair.Key,
            pair => resultsBySession[pair.Value.Id].ToArray()
        );
        var completed = rounds
            .Where(round => finalResults.GetValueOrDefault(round.Id) is { Length: > 0 })
            .Select(round => round.Id)
            .ToHashSet();
        var orderedRounds = rounds
            .OrderBy(round => round.StartDate, StringComparer.Ordinal)
            .ThenBy(round => round.Number)
            .ToArray();
        var roundById = orderedRounds.ToDictionary(round => round.Id);
        var sessionById = sessions.ToDictionary(session => session.Id);

        var champions = new List<SeasonChampionDto>();
        foreach (var round in orderedRounds.Where(round => round.LevelCode == "world_championship"))
        {
            var winner = Classified(finalResults.GetValueOrDefault(round.Id) ?? [])
                .FirstOrDefault(result => result.Position == 1);
            if (winner is not null)
                champions.Add(
                    new(
                        "World Champion",
                        "world_champion",
                        winner.RiderId,
                        winner.Name,
                        winner.CountryCode,
                        round.Id
                    )
                );
        }
        var championships = systems
            .Select(system =>
                Championship(
                    system,
                    orderedRounds,
                    completed,
                    results,
                    sessionById,
                    champions.Select(champion => champion.RiderId).ToHashSet()
                )
            )
            .OfType<ChampionshipBattleDto>()
            .ToArray();

        foreach (var championship in championships.Where(item => item.Complete))
        {
            var winner = championship.Riders.FirstOrDefault(rider =>
                rider.RiderId == championship.ChampionRiderId
            );
            if (winner is not null)
                champions.Add(
                    new(
                        $"{championship.Name} Champion",
                        "series_champion",
                        winner.RiderId,
                        winner.Name,
                        winner.CountryCode,
                        null
                    )
                );
        }

        var pointsLost =
            championships.Length > 0
                ? PointsLost(
                    championships[0],
                    finals,
                    finalResults,
                    completed,
                    results,
                    sessionById
                )
                : ([], null);

        var swings = PositionSwings(orderedRounds, sessions, resultsBySession, finals, completed);

        return new SeasonInsightsDto(
            season,
            category,
            orderedRounds
                .Select(round => new SeasonInsightRoundDto(
                    round.Id,
                    round.Number,
                    round.Venue,
                    round.CountryCode,
                    round.StartDate,
                    round.LevelCode,
                    round.LevelName,
                    completed.Contains(round.Id)
                ))
                .ToArray(),
            championships,
            champions,
            PeakPerformances(championships, results, sessionById, finalResults),
            orderedRounds
                .Where(round => completed.Contains(round.Id))
                .Select(round => new RoundFieldSpreadDto(
                    round.Id,
                    AnalyticsService.BuildFieldSpread(
                        Classified(finalResults[round.Id])
                            .Select(result => new JsonObject
                            {
                                ["position"] = result.Position,
                                ["race_time_ms"] = result.RaceTimeMs,
                            })
                            .ToArray(),
                        Classified(finalResults[round.Id])
                            .Select(result => result.RaceTimeMs!.Value)
                            .DefaultIfEmpty()
                            .Min()
                    )
                ))
                .ToArray(),
            orderedRounds
                .Where(round => completed.Contains(round.Id))
                .Select(round => Competitiveness(round.Id, finalResults[round.Id]))
                .ToArray(),
            SeasonSwings(swings, completed.Count),
            SectorImpact(orderedRounds, sessions, resultsBySession, roundById),
            pointsLost.Riders,
            pointsLost.Leader
        );
    }

    private const int PointsLostRiders = 10;
    private const int PointsLostFirstSplit = 2;
    private const int PointsLostMinimumDrop = 3;

    /// <summary>
    /// Points lost in the finals of a championship's calendar. At each split from the second on,
    /// every rider through it is ranked by split time against the whole final (DNF riders
    /// included while they have times); a rider's best such place is what they were on course
    /// for, worth the points the rider who finished there scored in that final. A final counts
    /// when they then dropped at least three places or did not finish, and lost points by it.
    /// </summary>
    internal static (IReadOnlyList<PointsLostDto> Riders, PointsLostDto? Leader) PointsLost(
        ChampionshipBattleDto championship,
        IReadOnlyDictionary<long, InsightSession> finals,
        IReadOnlyDictionary<long, InsightResult[]> finalResults,
        IReadOnlySet<long> completed,
        IReadOnlyList<InsightResult> allResults,
        IReadOnlyDictionary<long, InsightSession> sessions
    )
    {
        var systemId = championship.PointsSystemId;
        var calendar = championship.RoundIds.Where(completed.Contains).ToHashSet();
        var standings = allResults
            .Where(result =>
                sessions.TryGetValue(result.SessionId, out var session)
                && calendar.Contains(session.RoundId)
            )
            .GroupBy(result => result.RiderId)
            .ToDictionary(
                group => group.Key,
                group =>
                    group.Sum(result =>
                        result
                            .Points.Where(award => award.SystemId == systemId)
                            .Sum(award => award.Points)
                    )
            );
        int Place(long riderId, decimal points) =>
            1 + standings.Count(pair => pair.Key != riderId && pair.Value > points);
        var incidents = new List<(InsightResult Rider, PointsLostIncidentDto Incident)>();
        var started = new List<(InsightResult Rider, long RoundId, decimal Scored)>();
        foreach (var roundId in championship.RoundIds.Where(completed.Contains))
        {
            if (!finals.ContainsKey(roundId))
                continue;
            var results = finalResults.GetValueOrDefault(roundId) ?? [];
            decimal Scored(InsightResult result) =>
                result.Points.Where(award => award.SystemId == systemId).Sum(award => award.Points);
            var classified = Classified(results);
            var pointsByPlace = classified
                .GroupBy(result => result.Position!.Value)
                .ToDictionary(group => group.Key, group => Scored(group.First()));
            if (pointsByPlace.Count == 0 || pointsByPlace.Values.All(points => points == 0))
                continue;
            var splitCount = results
                .Select(result => result.Splits.Keys.DefaultIfEmpty().Max())
                .DefaultIfEmpty()
                .Max();
            var best = new Dictionary<long, (int Split, int Place)>();
            for (var split = PointsLostFirstSplit; split <= splitCount; split++)
            {
                var ranked = results
                    .Where(result => result.Splits.ContainsKey(split))
                    .OrderBy(result => result.Splits[split])
                    .ToArray();
                for (var index = 0; index < ranked.Length; index++)
                {
                    var place = index + 1;
                    if (
                        !best.TryGetValue(ranked[index].RiderId, out var current)
                        || place < current.Place
                    )
                        best[ranked[index].RiderId] = (split, place);
                }
            }
            var classifiedIds = classified.Select(result => result.RiderId).ToHashSet();
            foreach (var result in results)
                started.Add((result, roundId, Scored(result)));
            foreach (var result in results)
            {
                if (!best.TryGetValue(result.RiderId, out var atSplit))
                    continue;
                var finished = classifiedIds.Contains(result.RiderId);
                var finalPosition = finished ? result.Position : null;
                if (finished && finalPosition - atSplit.Place < PointsLostMinimumDrop)
                    continue;
                var expected = pointsByPlace.GetValueOrDefault(atSplit.Place);
                var scored = Scored(result);
                var lost = expected - scored;
                if (lost <= 0)
                    continue;
                incidents.Add(
                    (
                        result,
                        new PointsLostIncidentDto(
                            roundId,
                            atSplit.Split,
                            atSplit.Place,
                            finalPosition,
                            finished ? null : result.Status?.Trim(),
                            expected,
                            scored,
                            lost
                        )
                    )
                );
            }
        }
        var incidentsByRider = incidents.ToLookup(
            item => item.Rider.RiderId,
            item => item.Incident
        );
        var riders = started
            .GroupBy(final => final.Rider.RiderId)
            .Select(group =>
            {
                var rider = group.First().Rider;
                var lost = incidentsByRider[rider.RiderId].ToArray();
                var lostByRound = lost.GroupBy(incident => incident.RoundId)
                    .ToDictionary(item => item.Key, item => item.Sum(incident => incident.Lost));
                return new PointsLostDto(
                    rider.RiderId,
                    rider.Name,
                    rider.CountryCode,
                    lost.Sum(incident => incident.Lost),
                    group
                        .Select(final => new PointsLostFinalDto(
                            final.RoundId,
                            final.Scored,
                            lostByRound.GetValueOrDefault(final.RoundId)
                        ))
                        .ToArray(),
                    lost.OrderByDescending(incident => incident.Lost).ToArray()
                )
                {
                    SeasonPoints = standings.GetValueOrDefault(rider.RiderId),
                    Position = Place(rider.RiderId, standings.GetValueOrDefault(rider.RiderId)),
                    PotentialPosition = Place(
                        rider.RiderId,
                        standings.GetValueOrDefault(rider.RiderId)
                            + lost.Sum(incident => incident.Lost)
                    ),
                };
            })
            .ToArray();
        var leaderId = championship.Riders.FirstOrDefault()?.RiderId;
        return (
            riders
                .Where(rider => rider.Total > 0)
                .OrderByDescending(rider => rider.Total)
                .ThenBy(rider => rider.Name, StringComparer.Ordinal)
                .Take(PointsLostRiders)
                .ToArray(),
            riders.FirstOrDefault(rider => rider.RiderId == leaderId)
        );
    }

    /// <summary>Classified finishers with a time, in finishing order; DNS, DNF and DSQ left out.</summary>
    internal static IReadOnlyList<InsightResult> Classified(IEnumerable<InsightResult> results) =>
        results
            .Where(result =>
                result.Position is > 0
                && result.RaceTimeMs is > 0
                && result.Classified != false
                && !string.Equals(result.Status?.Trim(), "DNS", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(result.Status?.Trim(), "DNF", StringComparison.OrdinalIgnoreCase)
                && !DownhillPaceCalculator.IsDisqualified(result.Status)
            )
            .OrderBy(result => result.Position)
            .ThenBy(result => result.RaceTimeMs)
            .ToArray();

    /// <summary>
    /// The most points one rider can score in a round: every scoring stage's best award, with
    /// alternative qualifying formats (QUALI or Q1) counted once.
    /// </summary>
    internal static decimal MaxRoundPoints(InsightSystem system, bool seasonFinal) =>
        system
            .Stages.Where(stage => seasonFinal ? stage.AwardsOnSeasonFinal : stage.Awards)
            .GroupBy(stage => stage.Type is "qualifying" or "qualifying_1" ? "q1" : stage.Type)
            .Sum(group =>
                group.Max(stage =>
                    seasonFinal && stage.MaxSeasonFinalPoints > 0
                        ? stage.MaxSeasonFinalPoints
                        : stage.MaxPoints
                )
            );

    private static ChampionshipBattleDto? Championship(
        InsightSystem system,
        IReadOnlyList<InsightRound> rounds,
        HashSet<long> completed,
        IReadOnlyList<InsightResult> results,
        IReadOnlyDictionary<long, InsightSession> sessions,
        IReadOnlySet<long> alwaysShown
    )
    {
        var calendar = rounds
            .Where(round => round.LevelId == system.LevelId && round.RankId == system.RankId)
            .ToArray();
        // A one-off event (a world championship) is a title race of its own, not a points battle.
        if (calendar.Length < 2)
            return null;
        var calendarIds = calendar.Select(round => round.Id).ToHashSet();
        var points = results
            .Where(result => sessions.ContainsKey(result.SessionId))
            .SelectMany(result =>
                result
                    .Points.Where(award => award.SystemId == system.Id)
                    .Select(award =>
                        (Result: result, Round: sessions[result.SessionId].RoundId, award.Points)
                    )
            )
            .Where(item => calendarIds.Contains(item.Round) && completed.Contains(item.Round))
            .ToArray();
        if (points.Length == 0)
            return null;
        var done = calendar.Where(round => completed.Contains(round.Id)).ToArray();
        var maxPoints = calendar
            .Select(round => new RoundMaxPointsDto(
                round.Id,
                MaxRoundPoints(system, round.IsSeasonFinal)
            ))
            .ToArray();
        // Points still available after each completed round: every later round of the calendar.
        var remainingAfter = done.ToDictionary(
            round => round.Id,
            round =>
                maxPoints
                    .Skip(Array.FindIndex(calendar, item => item.Id == round.Id) + 1)
                    .Sum(item => item.Points)
        );
        var byRider = points
            .GroupBy(item => item.Result.RiderId)
            .Select(group =>
            {
                var perRound = group
                    .GroupBy(item => item.Round)
                    .ToDictionary(round => round.Key, round => round.Sum(item => item.Points));
                var total = 0m;
                var steps = done.Select(round =>
                    {
                        var scored = perRound.GetValueOrDefault(round.Id);
                        total += scored;
                        return new ChampionshipStepDto(round.Id, scored, total);
                    })
                    .ToArray();
                var first = group.First().Result;
                return (first.RiderId, first.Name, first.CountryCode, Total: total, Steps: steps);
            })
            .OrderByDescending(rider => rider.Total)
            .ThenBy(rider => rider.Name, StringComparer.Ordinal)
            .ToArray();
        // After each round: the leader's total, and who can no longer reach it.
        var leaderAfter = done.Select(
                (round, index) => byRider.Max(rider => rider.Steps[index].Total)
            )
            .ToArray();
        long? EliminatedAfter(int riderIndex)
        {
            for (var index = 0; index < done.Length; index++)
            {
                var gap = leaderAfter[index] - byRider[riderIndex].Steps[index].Total;
                if (gap > remainingAfter[done[index].Id])
                    return done[index].Id;
            }
            return null;
        }
        var complete = done.Length == calendar.Length;
        long? clinched = null;
        if (byRider.Length > 0)
        {
            for (var index = 0; index < done.Length; index++)
            {
                var leader = byRider.OrderByDescending(rider => rider.Steps[index].Total).First();
                // Clinched once the eventual champion leads by more than is left to win.
                if (leader.RiderId != byRider[0].RiderId)
                    continue;
                var second = byRider
                    .Where(rider => rider.RiderId != leader.RiderId)
                    .Select(rider => rider.Steps[index].Total)
                    .DefaultIfEmpty()
                    .Max();
                if (leader.Steps[index].Total - second > remainingAfter[done[index].Id])
                {
                    clinched = done[index].Id;
                    break;
                }
            }
        }
        // The leading riders, plus the season's world champion wherever they finished.
        var riders = byRider
            .Select(
                (rider, index) =>
                    index < ChampionshipRiders || alwaysShown.Contains(rider.RiderId)
                        ? new ChampionshipRiderDto(
                            rider.RiderId,
                            rider.Name,
                            rider.CountryCode,
                            index + 1,
                            rider.Total,
                            rider.Steps,
                            index == 0 ? null : EliminatedAfter(index)
                        )
                        : null
            )
            .OfType<ChampionshipRiderDto>()
            .ToArray();
        // Points by nationality over the whole standings; riders come sorted, so a group's first is its best.
        var countries = byRider
            .Where(rider => rider.Total > 0 && !string.IsNullOrWhiteSpace(rider.CountryCode))
            .GroupBy(rider => rider.CountryCode!.Trim().ToUpperInvariant())
            .Select(group =>
            {
                var best = group.First();
                return new ChampionshipCountryDto(
                    group.Key,
                    group.Sum(rider => rider.Total),
                    group.Count(),
                    best.RiderId,
                    best.Name,
                    best.Total
                );
            })
            .OrderByDescending(country => country.Points)
            .ThenBy(country => country.CountryCode, StringComparer.Ordinal)
            .ToArray();
        return new ChampionshipBattleDto(
            system.Id,
            system.LevelName ?? "Championship",
            system.LevelCode,
            calendar.Select(round => round.Id).ToArray(),
            done.Length,
            complete,
            maxPoints,
            riders,
            countries,
            complete || clinched is not null ? byRider[0].RiderId : null,
            clinched
        );
    }

    private static IReadOnlyList<PeakPerformanceDto> PeakPerformances(
        IReadOnlyList<ChampionshipBattleDto> championships,
        IReadOnlyList<InsightResult> results,
        IReadOnlyDictionary<long, InsightSession> sessions,
        IReadOnlyDictionary<long, InsightResult[]> finals
    )
    {
        var names = championships.ToDictionary(item => item.PointsSystemId, item => item.Name);
        return results
            .Where(result => sessions.ContainsKey(result.SessionId))
            .SelectMany(result =>
                result
                    .Points.Where(award => names.ContainsKey(award.SystemId))
                    .Select(award => (result, Round: sessions[result.SessionId].RoundId, award))
            )
            .GroupBy(item => (item.result.RiderId, item.Round, item.award.SystemId))
            .Select(group =>
            {
                var rider = group.First().result;
                var final = finals
                    .GetValueOrDefault(group.Key.Round)
                    ?.FirstOrDefault(result => result.RiderId == group.Key.RiderId);
                return new PeakPerformanceDto(
                    rider.RiderId,
                    rider.Name,
                    rider.CountryCode,
                    group.Key.Round,
                    names[group.Key.SystemId],
                    group.Sum(item => item.award.Points),
                    final?.Position
                );
            })
            .Where(item => item.Points > 0)
            // Each rider's best round.
            .GroupBy(item => item.RiderId)
            .Select(group =>
                group
                    .OrderByDescending(item => item.Points)
                    .ThenBy(item => item.FinalPosition ?? int.MaxValue)
                    .First()
            )
            .OrderByDescending(item => item.Points)
            .ThenBy(item => item.FinalPosition ?? int.MaxValue)
            .Take(PeakRiders)
            .ToArray();
    }

    internal static RoundCompetitivenessDto Competitiveness(
        long roundId,
        IReadOnlyList<InsightResult> final
    )
    {
        var classified = Classified(final);
        decimal? Gap(int place)
        {
            if (classified.Count < place)
                return null;
            return Math.Round(
                (classified[place - 1].RaceTimeMs!.Value - classified[0].RaceTimeMs!.Value) / 1000m,
                3
            );
        }
        var top10 = Gap(10);
        return new RoundCompetitivenessDto(
            roundId,
            classified.Count,
            Gap(2),
            Gap(5),
            top10,
            top10 is { } gap && classified.Count > 0
                ? Math.Round(gap * 100_000m / classified[0].RaceTimeMs!.Value, 2)
                : null
        );
    }

    private static IReadOnlyList<PositionSwingDto> PositionSwings(
        IReadOnlyList<InsightRound> rounds,
        IReadOnlyList<InsightSession> sessions,
        ILookup<long, InsightResult> results,
        IReadOnlyDictionary<long, InsightSession> finals,
        HashSet<long> completed
    )
    {
        var swings = new List<PositionSwingDto>();
        foreach (var round in rounds.Where(round => completed.Contains(round.Id)))
        {
            // Each rider's own last ranked session before the final: semi, then Q2, then
            // qualifying. A rider who went straight from Q1 to the final keeps their Q1 place.
            var preFinals = sessions
                .Where(session =>
                    session.RoundId == round.Id && PreFinalStages.ContainsKey(session.Type)
                )
                .OrderByDescending(session => PreFinalStages[session.Type].Stage)
                .ThenByDescending(session => session.Date, StringComparer.Ordinal)
                .ToArray();
            if (preFinals.Length == 0)
                continue;
            var before = new Dictionary<long, (int Position, string Label)>();
            foreach (var preFinal in preFinals)
            foreach (var result in Classified(results[preFinal.Id]))
                before.TryAdd(
                    result.RiderId,
                    (result.Position!.Value, PreFinalStages[preFinal.Type].Label)
                );
            foreach (var result in Classified(results[finals[round.Id].Id]))
            {
                if (!before.TryGetValue(result.RiderId, out var previous))
                    continue;
                swings.Add(
                    new PositionSwingDto(
                        result.RiderId,
                        result.Name,
                        result.CountryCode,
                        round.Id,
                        previous.Label,
                        previous.Position,
                        result.Position!.Value,
                        previous.Position - result.Position!.Value
                    )
                );
            }
        }
        return swings;
    }

    /// <summary>
    /// Each rider's median places gained (or lost) from their last session before the final to
    /// the final over the season, among riders with at least three finals (fewer while the season
    /// has fewer rounds): the ten best climbers and the ten worst. The median keeps one crash or
    /// one lucky run from deciding the order.
    /// </summary>
    private static IReadOnlyList<SeasonSwingDto> SeasonSwings(
        IReadOnlyList<PositionSwingDto> swings,
        int completedRounds
    )
    {
        var minimumFinals = Math.Max(1, Math.Min(3, completedRounds));
        var riders = swings
            .GroupBy(swing => swing.RiderId)
            .Where(group => group.Count() >= minimumFinals)
            .Select(group =>
            {
                var first = group.First();
                var changes = group.Select(swing => swing.Change).Order().ToArray();
                var middle = changes.Length / 2;
                var median =
                    changes.Length % 2 == 1
                        ? changes[middle]
                        : (changes[middle - 1] + changes[middle]) / 2.0;
                return new SeasonSwingDto(
                    first.RiderId,
                    first.Name,
                    first.CountryCode,
                    changes.Length,
                    changes.Sum(),
                    median
                );
            })
            .ToArray();
        return riders
            .OrderByDescending(rider => rider.Median)
            .ThenByDescending(rider => rider.Total)
            .Take(10)
            .Concat(riders.OrderBy(rider => rider.Median).ThenBy(rider => rider.Total).Take(10))
            .DistinctBy(rider => rider.RiderId)
            .ToArray();
    }

    private static SectorImpactDto SectorImpact(
        IReadOnlyList<InsightRound> rounds,
        IReadOnlyList<InsightSession> sessions,
        ILookup<long, InsightResult> results,
        IReadOnlyDictionary<long, InsightRound> roundById
    )
    {
        var cells = new List<SectorImpactCellDto>();
        foreach (var session in sessions.Where(session => SessionLabels.ContainsKey(session.Type)))
        {
            if (!roundById.ContainsKey(session.RoundId))
                continue;
            cells.AddRange(SectorCells(session, Classified(results[session.Id])));
        }
        var order = rounds.Select((round, index) => (round.Id, index)).ToDictionary();
        var types = cells.Select(cell => cell.Session).ToHashSet();
        return new SectorImpactDto(
            SessionLabels
                .Where(pair => types.Contains(pair.Key))
                .Select(pair => new SectorSessionOptionDto(pair.Key, pair.Value))
                .ToArray(),
            cells
                .OrderBy(cell => order[cell.RoundId])
                .ThenBy(cell => cell.Session)
                .ThenBy(cell => cell.SectorIndex)
                .ToArray()
        );
    }

    /// <summary>
    /// Sector times from the cumulative splits: S1 is the first split, each next sector the
    /// difference to the previous split, and the last sector runs from the last split to the
    /// finish. A sector counts only for riders with both of its bounds.
    /// </summary>
    internal static IReadOnlyList<SectorImpactCellDto> SectorCells(
        InsightSession session,
        IReadOnlyList<InsightResult> classified
    )
    {
        var splitCount = classified
            .Select(result => result.Splits.Keys.DefaultIfEmpty().Max())
            .DefaultIfEmpty()
            .Max();
        if (splitCount == 0)
            return [];
        var cells = new List<SectorImpactCellDto>();
        for (var sector = 1; sector <= splitCount + 1; sector++)
        {
            var times = classified
                .Select(result =>
                {
                    int? start = sector == 1 ? 0 : result.Splits.GetValueOrDefault(sector - 1);
                    int? end =
                        sector == splitCount + 1
                            ? result.RaceTimeMs
                            : result.Splits.GetValueOrDefault(sector);
                    if (sector > 1 && start is 0)
                        start = null;
                    if (end is 0)
                        end = null;
                    return start is { } from && end is { } to && to > from
                        ? (Result: result, Time: (double)(to - from))
                        : (Result: result, Time: double.NaN);
                })
                .Where(item => !double.IsNaN(item.Time))
                .ToArray();
            if (times.Length < MinimumSectorRiders)
                continue;
            var values = times.Select(item => item.Time).ToArray();
            var impact = Percentile(values, 0.9) - Percentile(values, 0.1);
            var median = Percentile(values, 0.5);
            cells.Add(
                new SectorImpactCellDto(
                    session.RoundId,
                    session.Type,
                    sector,
                    times.Length,
                    Math.Round((decimal)(impact / 1000), 3),
                    median > 0 ? Math.Round((decimal)(impact * 100 / median), 2) : 0,
                    Spearman(
                        times.Select(item => item.Time).ToArray(),
                        times.Select(item => (double)item.Result.Position!.Value).ToArray()
                    )
                )
            );
        }
        return cells;
    }

    internal static double Percentile(IReadOnlyList<double> values, double percentile)
    {
        var ordered = values.Order().ToArray();
        if (ordered.Length == 0)
            return 0;
        var rank = percentile * (ordered.Length - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        return ordered[lower] + (ordered[upper] - ordered[lower]) * (rank - lower);
    }

    /// <summary>Spearman's rank correlation, ties at their average rank.</summary>
    internal static decimal? Spearman(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        if (a.Count < 3)
            return null;
        var ra = Ranks(a);
        var rb = Ranks(b);
        var meanA = ra.Average();
        var meanB = rb.Average();
        double cov = 0,
            va = 0,
            vb = 0;
        for (var i = 0; i < ra.Length; i++)
        {
            cov += (ra[i] - meanA) * (rb[i] - meanB);
            va += (ra[i] - meanA) * (ra[i] - meanA);
            vb += (rb[i] - meanB) * (rb[i] - meanB);
        }
        return va == 0 || vb == 0 ? null : Math.Round((decimal)(cov / Math.Sqrt(va * vb)), 3);
    }

    private static double[] Ranks(IReadOnlyList<double> values)
    {
        var order = values
            .Select((value, index) => (value, index))
            .OrderBy(item => item.value)
            .ToArray();
        var ranks = new double[values.Count];
        for (var i = 0; i < order.Length; )
        {
            var j = i;
            while (j + 1 < order.Length && order[j + 1].value == order[i].value)
                j++;
            for (var k = i; k <= j; k++)
                ranks[order[k].index] = (i + j) / 2d + 1;
            i = j + 1;
        }
        return ranks;
    }
}

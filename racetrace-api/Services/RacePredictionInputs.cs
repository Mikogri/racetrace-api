using System.Globalization;
using System.Text.Json.Nodes;
using RaceTrace.Api.Models;

namespace RaceTrace.Api.Services;

/// <summary>Maps complete, category-specific session fields into independent pace and incident evidence.</summary>
internal static class RacePredictionInputs
{
    public const string PointsSelect =
        "id,competition_rank_id,valid_from_season,valid_to_season,competition_levels(code),categories(code),point_system_stages(session_type,awards_points,awards_points_on_season_final_round,point_rules(position_from,position_to,points,season_final_points))";

    public static string RoundId(JsonObject session) =>
        session.String("round_id")
        ?? session.Object("rounds")?.String("id")
        ?? session.Object("round_categories")?.String("round_id")
        ?? "";

    public static string Category(JsonObject session) =>
        session.Object("round_categories")?.Object("categories")?.String("code")
        ?? session.Object("categories")?.String("code")
        ?? "";

    public static DateTimeOffset? SessionDate(JsonObject session) =>
        ParseDate(session.String("session_date"));

    public static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var date
        )
            ? date
            : null;

    public static PaceSessionType Stage(JsonObject session) =>
        PaceService.ParseSessionType(session.String("session_type"), session.String("name"));

    public static int SessionOrder(JsonObject session) =>
        session.Int("session_order") is > 0 and var order
            ? order
            : Stage(session) switch
            {
                PaceSessionType.Final => 5,
                PaceSessionType.SemiFinal => 4,
                PaceSessionType.Qualifying2 => 3,
                PaceSessionType.Qualifying1 or PaceSessionType.Qualifying => 2,
                PaceSessionType.Seeding => 1,
                _ => 0,
            };

    public static string? KnownCondition(
        IReadOnlyList<JsonObject> sessions,
        IEnumerable<JsonObject> results
    )
    {
        var ids = results.Select(result => result.String("session_id")).ToHashSet();
        return sessions
            .Where(session => ids.Contains(session.String("id")))
            .OrderByDescending(SessionDate)
            .ThenByDescending(SessionOrder)
            .ThenByDescending(session => PublicDtoMapping.Long(session.String("id")))
            .Select(session => session.Object("conditions")?.String("name"))
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
    }

    public static string? Competition(JsonObject round) =>
        round.Object("competition_levels")?.String("code")
        ?? round.Object("competition_class")?.String("code");

    public static bool Classified(JsonObject row) =>
        row.Int("position") is > 0
        && row.String("status")?.ToUpperInvariant() is not ("DNS" or "DNF" or "DSQ");

    public static Dictionary<string, PredictionRun[]> BuildRuns(
        RankingDataBundle data,
        IReadOnlyList<RiderSessionPaceObservation> paceObservations,
        IReadOnlyDictionary<string, JsonObject> rounds,
        string category,
        IReadOnlySet<string> ids
    )
    {
        var weights = new SessionWeightOptions();
        var sessions = data
            .Sessions.Where(session =>
                ids.Contains(session.String("id")!)
                && Category(session) == category
                && weights.GetWeight(Stage(session)) > 0
                && rounds.ContainsKey(RoundId(session))
                && SessionDate(session).HasValue
            )
            .ToDictionary(session => session.String("id")!);
        var observations = paceObservations
            .Where(row => sessions.ContainsKey(row.SessionId))
            .ToDictionary(row => (row.SessionId, row.RiderId), row => row.Result);
        var runs = new List<(string Rider, PredictionRun Run)>();
        foreach (
            var group in data
                .Results.Where(row => sessions.ContainsKey(row.String("session_id")!))
                .GroupBy(row => row.String("session_id")!)
        )
        {
            var session = sessions[group.Key];
            var round = rounds[RoundId(session)];
            var final = Stage(session) == PaceSessionType.Final;
            var field = group.Count(Classified);
            foreach (
                var result in group
                    .Where(row => !string.IsNullOrWhiteSpace(row.String("rider_id")))
                    .GroupBy(row => row.String("rider_id")!)
                    .Select(rows => rows.First())
            )
            {
                var id = result.String("rider_id")!;
                var status = result.String("status")?.ToUpperInvariant();
                var excluded = status is "DNS" or "DSQ";
                observations.TryGetValue((group.Key, id), out var observation);
                var incident = observation?.IncidentSectorIndex is not null;
                var dnf = status == "DNF";
                var valid =
                    observation
                        ?.Sectors.Where(sector =>
                            sector.Score.HasValue
                            && sector.Status
                                is PaceSectorStatus.Valid
                                    or PaceSectorStatus.RecoveredAfterIncident
                        )
                        .Select(sector => sector.Score!.Value)
                        .ToArray()
                    ?? [];
                double? speed =
                    !incident && !dnf ? observation?.Pace
                    : valid.Length >= 3 ? valid.Average()
                    : null;
                var quality = speed.HasValue
                    ? (final ? 1.0 : .42) * (incident || dnf ? Math.Min(.5, valid.Length * .1) : 1)
                    : 0;
                double? rank =
                    Classified(result) && field > 1
                        ? Math.Clamp(
                            100.0 * (field - result.Int("position")!.Value) / (field - 1),
                            0,
                            100
                        )
                        : null;
                var condition =
                    session.Object("conditions")?.String("name")
                    ?? session
                        .Object("round_categories")
                        ?.Object("rounds")
                        ?.Object("conditions")
                        ?.String("name");
                runs.Add(
                    (
                        id,
                        new PredictionRun(
                            RoundId(session),
                            SessionDate(session)!.Value,
                            round.String("track_id") ?? "",
                            Competition(round) == "world_championship",
                            condition,
                            excluded ? null : speed,
                            quality,
                            incident,
                            dnf,
                            excluded,
                            rank,
                            final,
                            SessionOrder(session),
                            PublicDtoMapping.Long(session.String("id"))
                        )
                    )
                );
            }
        }
        return runs.GroupBy(item => item.Rider)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Run).ToArray());
    }

    public static (double Incident, double Dnf) RiskPriors(
        IReadOnlyDictionary<string, PredictionRun[]> history
    )
    {
        var finals = history
            .Values.SelectMany(value => value)
            .Where(run => run.Final && !run.Excluded)
            .ToArray();
        return (
            (finals.Count(run => run.Incident && !run.Dnf) + 8 * .08) / (finals.Length + 8),
            (finals.Count(run => run.Dnf) + 8 * .03) / (finals.Length + 8)
        );
    }

    public static double TitlePressure(
        string rider,
        IReadOnlyDictionary<string, double> points,
        double remainingPoints,
        int roundsRemaining
    )
    {
        if (
            remainingPoints <= 0
            || points.Count < 2
            || roundsRemaining > 3
            || !points.TryGetValue(rider, out var own)
            || own <= 0
        )
            return 0;
        var leader = points.Values.Max();
        var gap = leader - own;
        if (gap == 0)
            gap = own - points.Where(pair => pair.Key != rider).Max(pair => pair.Value);
        return (
                roundsRemaining <= 1 ? 1.0
                : roundsRemaining == 2 ? .6
                : .3
            ) * Math.Clamp(1 - gap / remainingPoints, 0, 1);
    }

    public static double MaximumPoints(
        IReadOnlyList<JsonObject> systems,
        int year,
        string category,
        string? rankId,
        bool finalRound
    )
    {
        var applicable = systems
            .Where(system =>
                system.Object("competition_levels")?.String("code") == "world_cup"
                && system.Object("categories")?.String("code") == category
                && (rankId is null || system.String("competition_rank_id") == rankId)
                && system.Int("valid_from_season") <= year
                && system.Int("valid_to_season") >= year
            )
            .ToArray();
        if (applicable.Length != 1)
            return 0;
        return applicable[0]
                .Array("point_system_stages")
                ?.OfType<JsonObject>()
                .Where(stage =>
                    stage.Bool(finalRound ? "awards_points_on_season_final_round" : "awards_points")
                    == true
                )
                .Sum(stage =>
                    stage
                        .Array("point_rules")
                        ?.OfType<JsonObject>()
                        .Where(rule => rule.Int("position_from") == 1)
                        .Select(rule =>
                            (double)(
                                (finalRound ? rule.Decimal("season_final_points") : null)
                                ?? rule.Decimal("points")
                                ?? 0
                            )
                        )
                        .DefaultIfEmpty(0)
                        .Max()
                    ?? 0
                )
            ?? 0;
    }
}

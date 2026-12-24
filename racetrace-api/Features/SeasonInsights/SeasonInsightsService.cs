using System.Globalization;
using System.Text.Json.Nodes;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Features.SeasonInsights;

/// <summary>
/// Loads one season and category (rounds, ranked sessions, results with splits and point awards,
/// points systems) and hands it to <see cref="SeasonInsightsCalculator"/>. Works for any number
/// of points championships: each points system valid for the season with its own calendar.
/// The peak performances carry each rider's season rating from <see cref="RankingService"/>
/// (its cached snapshot), so the page needs no separate ranking request.
/// </summary>
public sealed class SeasonInsightsService(
    ISupabaseRestClient supabase,
    DomainQueryService domain,
    RankingService? ranking = null
)
{
    private const int RatingRiders = 150;

    private const int PageSize = 1000;
    private const int IdBatch = 40;

    private static readonly HashSet<string> RankedTypes =
    [
        "final",
        "semi_final",
        "qualifying",
        "qualifying_1",
        "qualifying_2",
        "seeding",
    ];

    public async Task<SeasonInsightsDto> GetAsync(
        int season,
        string category,
        CancellationToken cancellationToken
    )
    {
        var publicCategory = PublicApiCodes.ToPublicCategory(category) ?? category;
        var empty = new SeasonInsightsDto(
            season,
            publicCategory,
            [],
            [],
            [],
            [],
            [],
            [],
            [],
            new SectorImpactDto([], []),
            [],
            null
        );
        var categoryId = await domain.FindCategoryIdByCodeAsync(
            category,
            cancellationToken: cancellationToken
        );
        if (categoryId is null)
            return empty;

        var roundRows = await supabase.GetAsync(
            new SupabaseQuery("rounds")
                .Select(
                    "id,round_number,start_date,is_season_final_round,competition_level_id,"
                        + "competition_rank_id,competition_levels(code,name),tracks(name,venue,country_code)"
                )
                .Filter("season_year", "eq", season),
            cancellationToken: cancellationToken
        );
        var rounds = roundRows
            .Data.Select(row =>
            {
                var track = row.Object("tracks");
                var level = row.Object("competition_levels");
                return new InsightRound(
                    Long(row.String("id")),
                    row.Int("round_number"),
                    track?.String("venue") ?? track?.String("name"),
                    track?.String("country_code"),
                    row.String("start_date"),
                    row.String("competition_level_id"),
                    level?.String("code"),
                    level?.String("name"),
                    row.String("competition_rank_id"),
                    row.Bool("is_season_final_round") == true
                );
            })
            .ToArray();
        if (rounds.Length == 0)
            return empty;

        var sessionRows = await supabase.GetAsync(
            new SupabaseQuery("sessions")
                .Select("id,round_id,session_type,points_session_type_override,session_date")
                .In(
                    "round_id",
                    rounds.Select(round => round.Id.ToString(CultureInfo.InvariantCulture))
                )
                .Filter("category_id", "eq", categoryId),
            cancellationToken: cancellationToken
        );
        var sessions = sessionRows
            .Data.Select(row => new InsightSession(
                Long(row.String("id")),
                Long(row.String("round_id")),
                PublicApiCodes.ToPublicSessionType(row.String("session_type")) ?? "",
                row.String("session_date")
            ))
            .Where(session => RankedTypes.Contains(session.Type))
            .ToArray();

        var results = new List<InsightResult>();
        foreach (var batch in sessions.Chunk(IdBatch))
        {
            for (var offset = 0; ; offset += PageSize)
            {
                var page = await supabase.GetAsync(
                    new SupabaseQuery("results")
                        .Select(
                            "id,session_id,rider_id,position,race_time_ms,status,is_classified,"
                                + "riders(first_name,last_name,nation),"
                                + "time_splits(split_index,race_time),"
                                + "result_points(points_system_id,points_awarded)"
                        )
                        .In(
                            "session_id",
                            batch.Select(session =>
                                session.Id.ToString(CultureInfo.InvariantCulture)
                            )
                        )
                        .Order("id", descending: false)
                        .Limit(PageSize)
                        .Offset(offset),
                    cancellationToken: cancellationToken
                );
                results.AddRange(page.Data.Select(ToResult).OfType<InsightResult>());
                if (page.Data.Count < PageSize)
                    break;
            }
        }

        var systemRows = await supabase.GetAsync(
            new SupabaseQuery("points_systems")
                .Select(
                    "id,competition_level_id,competition_rank_id,competition_levels(code,name),"
                        + "point_system_stages(session_type,awards_points,awards_points_on_season_final_round,"
                        + "point_rules(points,season_final_points))"
                )
                .Filter("category_id", "eq", categoryId)
                .Filter("discipline", "eq", "DHI")
                .Filter("valid_from_season", "lte", season)
                .Filter("valid_to_season", "gte", season),
            cancellationToken: cancellationToken
        );
        var systems = systemRows
            .Data.Select(row =>
            {
                var level = row.Object("competition_levels");
                var stages = (row.Array("point_system_stages")?.OfType<JsonObject>() ?? [])
                    .Select(stage =>
                    {
                        var rules = (
                            stage.Array("point_rules")?.OfType<JsonObject>() ?? []
                        ).ToArray();
                        return new InsightStage(
                            PublicApiCodes.ToPublicSessionType(stage.String("session_type")) ?? "",
                            stage.Bool("awards_points") == true,
                            stage.Bool("awards_points_on_season_final_round") == true,
                            rules
                                .Select(rule => rule.Decimal("points") ?? 0)
                                .DefaultIfEmpty()
                                .Max(),
                            rules
                                .Select(rule => rule.Decimal("season_final_points") ?? 0)
                                .DefaultIfEmpty()
                                .Max()
                        );
                    })
                    .ToArray();
                return new InsightSystem(
                    Long(row.String("id")),
                    row.String("competition_level_id"),
                    row.String("competition_rank_id"),
                    level?.String("code"),
                    level?.String("name"),
                    stages
                );
            })
            .ToArray();

        var insights = SeasonInsightsCalculator.Calculate(
            season,
            publicCategory,
            rounds,
            sessions,
            results,
            systems
        );
        return await WithRatingsAsync(insights, season, category, cancellationToken);
    }

    /// <summary>Each peak performance with the rider's season rating, when the ranking has it.</summary>
    private async Task<SeasonInsightsDto> WithRatingsAsync(
        SeasonInsightsDto insights,
        int season,
        string category,
        CancellationToken cancellationToken
    )
    {
        if (ranking is null || insights.PeakPerformances.Count == 0)
            return insights;
        Dictionary<long, decimal?> ratings;
        try
        {
            var response = await ranking.ListRankingAsync(
                new Microsoft.AspNetCore.Http.QueryCollection(
                    new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
                    {
                        ["season"] = season.ToString(CultureInfo.InvariantCulture),
                        ["category"] = category,
                        ["page"] = "1",
                        ["pageSize"] = RatingRiders.ToString(CultureInfo.InvariantCulture),
                    }
                ),
                cancellationToken
            );
            ratings = response.Items.ToDictionary(rider => rider.RiderId, rider => rider.Rating);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Without the ranking the rest of the insights still stand; the peaks go unrated.
            return insights;
        }
        return insights with
        {
            PeakPerformances = insights
                .PeakPerformances.Select(peak =>
                    peak with
                    {
                        Rating = ratings.GetValueOrDefault(peak.RiderId),
                    }
                )
                .ToArray(),
        };
    }

    private static InsightResult? ToResult(JsonObject row)
    {
        var id = Long(row.String("id"));
        var riderId = Long(row.String("rider_id"));
        if (id == 0 || riderId == 0)
            return null;
        var rider = row.Object("riders");
        var splits = (row.Array("time_splits")?.OfType<JsonObject>() ?? [])
            .Where(split => split.Int("split_index") is > 0 && split.Int("race_time") is > 0)
            .GroupBy(split => split.Int("split_index")!.Value)
            .ToDictionary(group => group.Key, group => group.First().Int("race_time")!.Value);
        var points = (row.Array("result_points")?.OfType<JsonObject>() ?? [])
            .Select(award => new InsightPoints(
                Long(award.String("points_system_id")),
                award.Decimal("points_awarded") ?? 0
            ))
            .ToArray();
        return new InsightResult(
            id,
            Long(row.String("session_id")),
            riderId,
            rider is null ? "Unknown rider" : rider.DisplayName(),
            rider?.String("nation"),
            row.Int("position"),
            row.Int("race_time_ms"),
            row.String("status"),
            row.Bool("is_classified"),
            splits,
            points
        );
    }

    private static long Long(string? value) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : 0;
}

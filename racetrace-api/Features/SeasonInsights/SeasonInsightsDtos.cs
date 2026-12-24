using RaceTrace.Api.Models;

namespace RaceTrace.Api.Features.SeasonInsights;

/// <summary>Everything the Season Analytics page shows for one season and category.</summary>
public sealed record SeasonInsightsDto(
    int Season,
    string Category,
    IReadOnlyList<SeasonInsightRoundDto> Rounds,
    IReadOnlyList<ChampionshipBattleDto> Championships,
    IReadOnlyList<SeasonChampionDto> Champions,
    IReadOnlyList<PeakPerformanceDto> PeakPerformances,
    IReadOnlyList<RoundFieldSpreadDto> FieldSpreads,
    IReadOnlyList<RoundCompetitivenessDto> Competitiveness,
    IReadOnlyList<SeasonSwingDto> PositionSwings,
    SectorImpactDto SectorImpact,
    IReadOnlyList<PointsLostDto> PointsLost,
    PointsLostDto? PointsLostLeader
);

/// <summary>
/// A rider who lost championship points in finals: placed high at a split (the second or later)
/// and then dropped a long way or did not finish. `Total` sums every such final of the season.
/// </summary>
public sealed record PointsLostDto(
    long RiderId,
    string Name,
    string? CountryCode,
    decimal Total,
    IReadOnlyList<PointsLostFinalDto> Finals,
    IReadOnlyList<PointsLostIncidentDto> Incidents
)
{
    /// <summary>The rider's championship points over the completed rounds (every session).</summary>
    public decimal SeasonPoints { get; init; }

    /// <summary>Place in the championship standings.</summary>
    public int? Position { get; init; }

    /// <summary>
    /// Place in the standings had the rider kept the points lost (`SeasonPoints + Total`), against
    /// everyone else's actual points.
    /// </summary>
    public int? PotentialPosition { get; init; }
}

/// <summary>
/// Every final of the championship's calendar the rider started, in calendar order: the points
/// scored there and those lost (zero when the final does not count as a loss).
/// </summary>
public sealed record PointsLostFinalDto(long RoundId, decimal Scored, decimal Lost);

/// <summary>
/// One final: the rider's best place at split 2 or later (`Split`, `SplitPosition`), where they
/// finished (`FinalPosition`, null when they did not), the points that place was worth in this
/// final (`Expected`), the points scored and the difference.
/// </summary>
public sealed record PointsLostIncidentDto(
    long RoundId,
    int Split,
    int SplitPosition,
    int? FinalPosition,
    string? Status,
    decimal Expected,
    decimal Scored,
    decimal Lost
);

/// <summary>A round of the season in date order; `Completed` when its final has results.</summary>
public sealed record SeasonInsightRoundDto(
    long RoundId,
    int? RoundNumber,
    string? Venue,
    string? CountryCode,
    string? StartDate,
    string? LevelCode,
    string? LevelName,
    bool Completed
);

/// <summary>
/// One points championship (a points system with its own calendar, e.g. the World Cup overall),
/// with each leading rider's running total after every completed round.
/// </summary>
public sealed record ChampionshipBattleDto(
    long PointsSystemId,
    string Name,
    string? LevelCode,
    IReadOnlyList<long> RoundIds,
    int CompletedRounds,
    bool Complete,
    IReadOnlyList<RoundMaxPointsDto> MaxPoints,
    IReadOnlyList<ChampionshipRiderDto> Riders,
    IReadOnlyList<ChampionshipCountryDto> Countries,
    long? ChampionRiderId,
    long? ClinchedAfterRoundId
);

/// <summary>The most points one rider can still score in a round of the championship.</summary>
public sealed record RoundMaxPointsDto(long RoundId, decimal Points);

public sealed record ChampionshipRiderDto(
    long RiderId,
    string Name,
    string? CountryCode,
    int Position,
    decimal Total,
    IReadOnlyList<ChampionshipStepDto> Steps,
    long? EliminatedAfterRoundId
);

/// <summary>Points scored in a round and the running total after it.</summary>
/// <summary>
/// A country's championship points: every scoring rider of that nationality added up (not only
/// the leading riders listed in `Riders`), with its best rider.
/// </summary>
public sealed record ChampionshipCountryDto(
    string CountryCode,
    decimal Points,
    int Riders,
    long BestRiderId,
    string BestName,
    decimal BestTotal
);

public sealed record ChampionshipStepDto(long RoundId, decimal Points, decimal Total);

/// <summary>A title won this season: a championship's overall winner or a world champion.</summary>
public sealed record SeasonChampionDto(
    string Title,
    string Kind,
    long RiderId,
    string Name,
    string? CountryCode,
    long? RoundId
);

/// <summary>
/// A rider's best single round of the season, in championship points, with the rider's season
/// rating from the ranking of the same season and category (null outside its first 150 riders).
/// </summary>
public sealed record PeakPerformanceDto(
    long RiderId,
    string Name,
    string? CountryCode,
    long RoundId,
    string Championship,
    decimal Points,
    int? FinalPosition,
    decimal? Rating = null
);

public sealed record RoundFieldSpreadDto(long RoundId, FieldSpreadDto Spread);

/// <summary>How close a round's final was at the front, by time.</summary>
public sealed record RoundCompetitivenessDto(
    long RoundId,
    int Finishers,
    decimal? WinningMargin,
    decimal? Top5Gap,
    decimal? Top10Gap,
    decimal? Top10GapPercent
);

/// <summary>A rider's place before the final (the last ranked session) against the final.</summary>
public sealed record PositionSwingDto(
    long RiderId,
    string Name,
    string? CountryCode,
    long RoundId,
    string PreFinalLabel,
    int PreFinalPosition,
    int FinalPosition,
    int Change
);

/// <summary>A rider's final against pre-final places over the whole season.</summary>
public sealed record SeasonSwingDto(
    long RiderId,
    string Name,
    string? CountryCode,
    int Finals,
    int Total,
    double Median
);

public sealed record SectorImpactDto(
    IReadOnlyList<SectorSessionOptionDto> Sessions,
    IReadOnlyList<SectorImpactCellDto> Cells
);

public sealed record SectorSessionOptionDto(string Code, string Label);

/// <summary>
/// One sector of one round's session: the spread of riders' sector times between the 10th and
/// 90th percentile, relative to the median sector time, and how strongly sector order follows
/// the session's order (Spearman's rho).
/// </summary>
public sealed record SectorImpactCellDto(
    long RoundId,
    string Session,
    int SectorIndex,
    int Riders,
    decimal Impact,
    decimal RelativeImpact,
    decimal? PositionImpact
);

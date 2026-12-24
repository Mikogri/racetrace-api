namespace RaceTrace.Api.Features.Transfers;

/// <summary>One period a rider spent in a team, from <c>rider_team_history</c>.</summary>
public sealed record TeamStintDto(
    long Id,
    long RiderId,
    string? FirstName,
    string? LastName,
    string? CountryCode,
    long TeamId,
    string? TeamName,
    string? TeamCode,
    DateOnly ValidFrom,
    DateOnly? ValidTo
);

using System.Text.Json.Nodes;

namespace RaceTrace.Api.Models;

public sealed record RoundListItemDto(
    long RoundId,
    int? RoundNumber,
    int Season,
    string? ContextName,
    string? ImageUrl,
    long TrackId,
    string? TrackName,
    long? VenueId,
    string? VenueName,
    string? CountryCode,
    DateOnly? StartDate,
    DateOnly? EndDate,
    string Status,
    long? CompetitionClassId,
    string? CompetitionClassCode,
    string? CompetitionClassName,
    int? CompetitionClassPriority
);

/// <summary>One completed round on a track with the top of its final in one category.</summary>
public sealed record TrackEditionDto(RoundListItemDto Round, SessionResultsResponseDto? Final);

/// <summary>
/// A track's history in one response: its completed rounds, newest first, each with the first
/// five of its final (null where the category raced no final there).
/// </summary>
public sealed record TrackHistoryResponseDto(IReadOnlyList<TrackEditionDto> Items);

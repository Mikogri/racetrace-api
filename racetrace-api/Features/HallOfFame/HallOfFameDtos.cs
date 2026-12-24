namespace RaceTrace.Api.Models;

/// <summary>A rider inducted into the Hall of Fame and the date of induction.</summary>
public sealed record HallOfFameRiderDto(
    long RiderId,
    string? UciId,
    string? FirstName,
    string? LastName,
    string? Nation,
    string? Gender,
    DateOnly InductedOn
);

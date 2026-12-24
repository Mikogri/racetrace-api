using System.Globalization;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Features.Transfers;

/// <summary>
/// Reads every rider's team periods so a client can draw each rider's path through teams. A move is
/// two consecutive periods of one rider; a rider's first period is their arrival.
/// </summary>
public sealed class TransfersService(ISupabaseRestClient supabase)
{
    private const int PageSize = 1000;
    private const string Select =
        "id,rider_id,team_id,valid_from,valid_to,"
        + "riders(first_name,last_name,nation),teams(name,code)";

    /// <summary>All team periods, ordered by rider and start date.</summary>
    public async Task<IReadOnlyList<TeamStintDto>> ListStintsAsync(
        CancellationToken cancellationToken
    )
    {
        var stints = new List<TeamStintDto>();
        for (var offset = 0; ; offset += PageSize)
        {
            var page = await supabase.GetAsync(
                new SupabaseQuery("rider_team_history")
                    .Select(Select)
                    .Order("rider_id", descending: false)
                    .Order("valid_from", descending: false)
                    .Limit(PageSize)
                    .Offset(offset),
                cancellationToken: cancellationToken
            );
            stints.AddRange(page.Data.Select(ToDto).OfType<TeamStintDto>());
            if (page.Data.Count < PageSize)
                return stints;
        }
    }

    private static TeamStintDto? ToDto(System.Text.Json.Nodes.JsonObject row)
    {
        if (
            !TryLong(row.String("id"), out var id)
            || !TryLong(row.String("rider_id"), out var riderId)
            || !TryLong(row.String("team_id"), out var teamId)
            || !DateOnly.TryParse(
                row.String("valid_from"),
                CultureInfo.InvariantCulture,
                out var validFrom
            )
        )
        {
            return null;
        }

        DateOnly? validTo = DateOnly.TryParse(
            row.String("valid_to"),
            CultureInfo.InvariantCulture,
            out var end
        )
            ? end
            : null;
        var rider = row.Object("riders");
        var team = row.Object("teams");
        return new TeamStintDto(
            id,
            riderId,
            rider?.String("first_name"),
            rider?.String("last_name"),
            rider?.String("nation"),
            teamId,
            team?.String("name"),
            team?.String("code"),
            validFrom,
            validTo
        );
    }

    private static bool TryLong(string? value, out long result) =>
        long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}

using System.Globalization;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Models;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Features.HallOfFame;

/// <summary>Reads Hall of Fame membership from <c>riders.hall_of_fame_inducted_on</c>.</summary>
public sealed class HallOfFameService(ISupabaseRestClient supabase)
{
    private const string Select =
        "id,uci_id,first_name,last_name,nation,gender,hall_of_fame_inducted_on";

    /// <summary>Lists inducted riders, oldest induction first, then by last name.</summary>
    public async Task<IReadOnlyList<HallOfFameRiderDto>> ListRidersAsync(
        CancellationToken cancellationToken
    )
    {
        var result = await supabase.GetAsync(
            new SupabaseQuery("riders")
                .Select(Select)
                .Filter("hall_of_fame_inducted_on", "not.is", "null")
                .Order("hall_of_fame_inducted_on", descending: false)
                .Order("last_name", descending: false),
            cancellationToken: cancellationToken
        );

        return result
            .Data.Select(row =>
            {
                var inducted = row.String("hall_of_fame_inducted_on");
                if (
                    !long.TryParse(
                        row.String("id"),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var id
                    )
                    || !DateOnly.TryParse(
                        inducted,
                        CultureInfo.InvariantCulture,
                        out var inductedOn
                    )
                )
                {
                    return null;
                }

                return new HallOfFameRiderDto(
                    id,
                    row.String("uci_id"),
                    row.String("first_name"),
                    row.String("last_name"),
                    row.String("nation"),
                    row.String("gender"),
                    inductedOn
                );
            })
            .OfType<HallOfFameRiderDto>()
            .ToArray();
    }
}

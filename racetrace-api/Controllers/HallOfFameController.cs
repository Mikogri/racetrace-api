using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using RaceTrace.Api.Features.HallOfFame;
using RaceTrace.Api.Models;

namespace RaceTrace.Api.Controllers;

[ApiController]
[Route("api/v1/hall-of-fame")]
public sealed class HallOfFameController(HallOfFameService hallOfFame) : ControllerBase
{
    /// <summary>Riders in the database who are inducted into the Hall of Fame.</summary>
    [HttpGet("riders")]
    [OutputCache(PolicyName = "hall-of-fame")]
    [ProducesResponseType(typeof(IReadOnlyList<HallOfFameRiderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Riders(CancellationToken cancellationToken)
    {
        return Ok(await hallOfFame.ListRidersAsync(cancellationToken));
    }
}

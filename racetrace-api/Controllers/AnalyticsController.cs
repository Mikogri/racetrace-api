using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Controllers;

[ApiController]
[Route("api/v1/analytics")]
public sealed class AnalyticsController : ControllerBase
{
    private readonly AnalyticsService _analytics;

    public AnalyticsController(AnalyticsService analytics)
    {
        _analytics = analytics;
    }

    [HttpGet("round-profile")]
    [OutputCache(PolicyName = "analytics")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.RoundProfileResponseDto),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> RoundProfile(CancellationToken cancellationToken)
    {
        return Ok(await _analytics.GetRoundProfileAsync(Request.Query, cancellationToken));
    }

    /// <summary>
    /// One season and category at a glance: every points championship round by round (with the
    /// round after which each rider could no longer win), the titles, the best single rounds,
    /// field spread and competitiveness per final, position swings from the pre-final to the
    /// final, and the time spread of every sector of every ranked session.
    /// </summary>
    [HttpGet("season-insights")]
    [OutputCache(PolicyName = "analytics")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Features.SeasonInsights.SeasonInsightsDto),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> SeasonInsights(
        [FromQuery] int season,
        [FromQuery] string category,
        [FromServices] RaceTrace.Api.Features.SeasonInsights.SeasonInsightsService insights,
        CancellationToken cancellationToken
    )
    {
        if (season <= 0 || string.IsNullOrWhiteSpace(category))
            return BadRequest();
        return Ok(await insights.GetAsync(season, category, cancellationToken));
    }

    [HttpGet("riders/{riderId}/pressure-performance")]
    [OutputCache(PolicyName = "analytics")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.PressurePerformanceResponseDto),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> PressurePerformance(
        string riderId,
        CancellationToken cancellationToken
    )
    {
        return Ok(
            await _analytics.GetPressurePerformanceAsync(riderId, Request.Query, cancellationToken)
        );
    }
}

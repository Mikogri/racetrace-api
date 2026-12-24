using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using RaceTrace.Api.Infrastructure;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Controllers;

[ApiController]
[Route("api/v1/rounds")]
public sealed class RoundsController : ControllerBase
{
    private readonly RoundsService _rounds;
    private readonly QueryValidationService _validator;
    private readonly ResultsService? _results;

    public RoundsController(
        RoundsService rounds,
        QueryValidationService validator,
        ResultsService? results = null
    )
    {
        _rounds = rounds;
        _validator = validator;
        _results = results;
    }

    [HttpGet]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.PublicPagedResponse<RaceTrace.Api.Models.RoundListItemDto>),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        return Ok(await _rounds.ListRoundsAsync(Request.Query, cancellationToken));
    }

    [HttpGet("seasons")]
    [ProducesResponseType(typeof(System.Text.Json.Nodes.JsonObject), StatusCodes.Status200OK)]
    public async Task<IActionResult> Seasons(CancellationToken cancellationToken)
    {
        return Ok(new { items = await _rounds.ListSeasonsAsync(cancellationToken) });
    }

    /// <summary>
    /// A track's completed rounds with the first five of each final in one category: the history
    /// of a venue (Next Round) in one request instead of one per edition.
    /// </summary>
    [HttpGet("track-history")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.TrackHistoryResponseDto),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> TrackHistory(CancellationToken cancellationToken)
    {
        var trackId = _validator.StringAny(Request.Query, "trackId", "track_id");
        var category = _validator.StringAny(Request.Query, "category", "categoryCode");
        if (string.IsNullOrWhiteSpace(trackId) || string.IsNullOrWhiteSpace(category))
        {
            throw _validator.BadQuery("trackId and category are required.");
        }
        var results =
            _results ?? throw new InvalidOperationException("ResultsService is unavailable.");
        var rounds = await _rounds.ListRoundsAsync(
            new QueryCollection(
                new Dictionary<string, StringValues>
                {
                    ["trackId"] = trackId,
                    ["page"] = "1",
                    ["pageSize"] = "100",
                }
            ),
            cancellationToken
        );
        var completed = rounds
            .Items.Where(round =>
                string.Equals(round.Status, "completed", StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        var finals = await Task.WhenAll(
            completed.Select(async round =>
            {
                try
                {
                    return await results.ListPublicRoundResultsAsync(
                        round.RoundId.ToString(CultureInfo.InvariantCulture),
                        new QueryCollection(
                            new Dictionary<string, StringValues>
                            {
                                ["category"] = category,
                                ["sessionType"] = "final",
                                ["page"] = "1",
                                ["pageSize"] = "5",
                            }
                        ),
                        cancellationToken
                    );
                }
                catch (ApiException exception)
                    when (exception.StatusCode == StatusCodes.Status404NotFound)
                {
                    // No final in this category at this round.
                    return null;
                }
            })
        );
        return Ok(
            new RaceTrace.Api.Models.TrackHistoryResponseDto(
                completed
                    .Select(
                        (round, index) =>
                            new RaceTrace.Api.Models.TrackEditionDto(round, finals[index])
                    )
                    .ToArray()
            )
        );
    }

    [HttpGet("{roundId}")]
    [ProducesResponseType(typeof(System.Text.Json.Nodes.JsonObject), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string roundId, CancellationToken cancellationToken)
    {
        return Ok(
            await _rounds.GetRoundAsync(
                roundId,
                _validator.Csv(Request.Query, "include"),
                cancellationToken
            )
        );
    }

    [HttpGet("{roundId:long}/image")]
    [ProducesResponseType(typeof(byte[]), StatusCodes.Status200OK)]
    public async Task<IActionResult> Image(long roundId, CancellationToken cancellationToken)
    {
        var image = await _rounds.GetRoundImageAsync(roundId, cancellationToken);
        if (image is null)
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "public, max-age=86400";
        if (!string.IsNullOrWhiteSpace(image.StorageUrl))
        {
            return Redirect(image.StorageUrl);
        }

        return File(image.Bytes!, image.ContentType);
    }

    [HttpGet("{roundId}/sessions")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.PublicPagedResponse<RaceTrace.Api.Models.CommonSessionDto>),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> Sessions(string roundId, CancellationToken cancellationToken)
    {
        return Ok(await _rounds.ListRoundSessionsAsync(roundId, Request.Query, cancellationToken));
    }

    [HttpGet("{roundId}/results")]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.SessionResultsResponseDto),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> Results(string roundId, CancellationToken cancellationToken)
    {
        return Ok(
            await (
                _results ?? throw new InvalidOperationException("ResultsService is unavailable.")
            ).ListPublicRoundResultsAsync(roundId, Request.Query, cancellationToken)
        );
    }
}

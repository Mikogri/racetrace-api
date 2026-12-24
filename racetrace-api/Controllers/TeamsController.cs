using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using RaceTrace.Api.Features.Transfers;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Controllers;

[ApiController]
[Route("api/v1/teams")]
public sealed class TeamsController : ControllerBase
{
    private readonly TeamsService _teams;
    private readonly TransfersService _transfers;

    public TeamsController(TeamsService teams, TransfersService transfers)
    {
        _teams = teams;
        _transfers = transfers;
    }

    /// <summary>Every rider's team periods, for drawing paths between teams.</summary>
    [HttpGet("transfers")]
    [OutputCache(PolicyName = "analytics")]
    [ProducesResponseType(typeof(IReadOnlyList<TeamStintDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Transfers(CancellationToken cancellationToken)
    {
        return Ok(await _transfers.ListStintsAsync(cancellationToken));
    }

    [HttpGet]
    [ProducesResponseType(
        typeof(RaceTrace.Api.Models.ListResponse<System.Text.Json.Nodes.JsonObject>),
        StatusCodes.Status200OK
    )]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        return Ok(await _teams.ListTeamsAsync(Request.Query, cancellationToken));
    }

    [HttpGet("{teamId}")]
    [ProducesResponseType(typeof(System.Text.Json.Nodes.JsonObject), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(string teamId, CancellationToken cancellationToken)
    {
        return Ok(await _teams.GetTeamAsync(teamId, cancellationToken));
    }
}

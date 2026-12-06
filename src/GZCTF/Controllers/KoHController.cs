using System.Net.Mime;
using GZCTF.Models;
using GZCTF.Models.Request.Game;
using GZCTF.Services.KoH;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace GZCTF.Controllers;

/// <summary>
/// Trusted backend APIs for KoH Game challenges.
/// </summary>
[ApiController]
[Route("api/koh")]
[Produces(MediaTypeNames.Application.Json)]
public class KoHController(IKoHGameService gameService, IStringLocalizer<Program> localizer) : Controller
{
    /// <summary>
    /// Verifies a team's participation token for this Game challenge.
    /// </summary>
    [HttpPost("verify-team")]
    [RequestSizeLimit(Limits.MaxKoHTeamVerifyBodyBytes)]
    [ProducesResponseType(typeof(KoHTeamVerificationModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> VerifyTeam([FromBody] KoHTeamVerificationRequest request,
        CancellationToken token)
    {
        var result = await gameService.VerifyTeamAsync(Request.Headers.Authorization.ToString(), request, token);
        return result.Data is { } data ? Ok(data) : Error(result);
    }

    /// <summary>
    /// Accepts a complete revision of one settlement unit.
    /// </summary>
    [HttpPut("results/{roundId}")]
    [RequestSizeLimit(Limits.MaxKoHReportBodyBytes)]
    [ProducesResponseType(typeof(KoHGameReportResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Report([FromRoute] string roundId, [FromBody] KoHGameReportRequest request,
        CancellationToken token)
    {
        var result = await gameService.ReportAsync(Request.Headers.Authorization.ToString(), roundId, request, token);
        return result.Data is { } data ? Ok(data) : Error(result);
    }

    private IActionResult Error<T>(KoHGameServiceResult<T> result)
    {
        var error = result.Error!;
        var title = error.Code switch
        {
            "invalid_reporter_token" => localizer[nameof(Resources.Program.KoHGame_InvalidReporterToken)],
            "team_not_eligible" => localizer[nameof(Resources.Program.KoHGame_TeamNotEligible)],
            "outside_scoring_window" => localizer[nameof(Resources.Program.KoHGame_OutsideScoringWindow)],
            "revision_conflict" => localizer[nameof(Resources.Program.KoHGame_RevisionConflict)],
            "stale_revision" => localizer[nameof(Resources.Program.KoHGame_StaleRevision)],
            _ => localizer[nameof(Resources.Program.KoHGame_InvalidReport)]
        };

        return StatusCode(result.Status, new RequestResponse<KoHGameError>(title, error, result.Status));
    }
}

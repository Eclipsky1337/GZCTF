using System.Net.Mime;
using System.Text;
using GZCTF.Models;
using GZCTF.Models.Request.Game;
using GZCTF.Services.KoH;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace GZCTF.Controllers;

/// <summary>
/// Trusted backend APIs for KoH Game challenges.
/// </summary>
[ApiController]
[Route("api/koh")]
[Produces(MediaTypeNames.Application.Json)]
public class KoHController(
    IKoHGameService gameService,
    KoHEligibilityNotifier notifier,
    IStringLocalizer<Program> localizer) : Controller
{
    /// <summary>
    /// How long an idle event stream waits before re-checking and sending a keep-alive.
    /// Also bounds how late a change can be delivered if its signal was missed.
    /// </summary>
    private static readonly TimeSpan EventStreamInterval = TimeSpan.FromSeconds(30);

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

    /// <summary>
    /// Server-sent events for the game backend.
    /// </summary>
    /// <remarks>
    /// On connect, and whenever the set changes, the stream sends the complete list of
    /// participation IDs that may currently play:
    /// <code>
    /// event: eligibility
    /// data: {"version":"9f3a…","participationIds":[101,102,105]}
    /// </code>
    /// Each event replaces the previous one, so a missed event is corrected by the next.
    /// Comment lines (<c>: keep-alive</c>) are sent while nothing changes. The stream ends
    /// when the reporter token is rotated or revoked; reconnect with the new token.
    /// A backend that does not subscribe still scores correctly: ineligible teams are
    /// always filtered by the platform.
    /// </remarks>
    [HttpGet("events")]
    [Produces("text/event-stream")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestResponse<KoHGameError>), StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Events(CancellationToken token)
    {
        var authorization = Request.Headers.Authorization.ToString();

        var snapshot = await gameService.GetEligibilitySnapshotAsync(authorization, token);
        if (snapshot is null)
            return Error(KoHGameServiceResult<KoHEligibilitySnapshot>.Failure("invalid_reporter_token",
                StatusCodes.Status401Unauthorized));

        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var subscription = notifier.Subscribe(snapshot.SessionId);
        string? sentVersion = null;

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (snapshot.Version != sentVersion)
                {
                    await WriteEligibilityAsync(snapshot, token);
                    sentVersion = snapshot.Version;
                }
                else
                {
                    await Response.WriteAsync(": keep-alive\n\n", token);
                }

                await Response.Body.FlushAsync(token);

                // Take the change signal before re-reading, so a change in between is not lost.
                var change = notifier.NextChange(snapshot.GameId);
                await KoHEligibilityNotifier.WaitAsync(change, EventStreamInterval, token);

                if (token.IsCancellationRequested)
                    break;

                snapshot = await gameService.GetEligibilitySnapshotAsync(authorization, token);
                if (snapshot is null)
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // client disconnected
        }

        return new EmptyResult();
    }

    private async Task WriteEligibilityAsync(KoHEligibilitySnapshot snapshot, CancellationToken token)
    {
        // Built by hand: the payload is a hex string and integers only.
        var data = new StringBuilder()
            .Append("event: eligibility\ndata: {\"version\":\"").Append(snapshot.Version)
            .Append("\",\"participationIds\":[")
            .AppendJoin(',', snapshot.ParticipationIds)
            .Append("]}\n\n")
            .ToString();

        await Response.WriteAsync(data, token);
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

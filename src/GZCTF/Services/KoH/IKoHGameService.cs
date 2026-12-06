using GZCTF.Models.Data;
using GZCTF.Models.Request.Game;

namespace GZCTF.Services.KoH;

public record KoHGameServiceResult<T>(T? Data, KoHGameError? Error, int Status)
{
    public static KoHGameServiceResult<T> Success(T data) => new(data, null, StatusCodes.Status200OK);

    public static KoHGameServiceResult<T> Failure(string code, int status, int? currentRevision = null) =>
        new(default, new KoHGameError(code, currentRevision), status);
}

public enum KoHScoringUpdateStatus
{
    Success,
    InvalidConfiguration,
    ConfigurationLocked
}

public sealed record KoHScoringUpdateResult(KoHGameState? State, KoHScoringUpdateStatus Status);

public interface IKoHGameService
{
    /// <summary>
    /// Verifies a participation token for a live or test reporter.
    /// </summary>
    Task<KoHGameServiceResult<KoHTeamVerificationModel>> VerifyTeamAsync(string? authorization,
        KoHTeamVerificationRequest request, CancellationToken token = default);

    /// <summary>
    /// Accepts one complete revision of a settlement unit.
    /// </summary>
    Task<KoHGameServiceResult<KoHGameReportResponse>> ReportAsync(string? authorization, string roundId,
        KoHGameReportRequest request, CancellationToken token = default);

    /// <summary>
    /// Gets or lazily creates the state of a KoH Game challenge.
    /// </summary>
    Task<KoHGameState> EnsureStateAsync(int challengeId, CancellationToken token = default);

    /// <summary>
    /// Updates scoring rules in place. Result type and settlement are locked
    /// after the first live report.
    /// </summary>
    Task<KoHScoringUpdateResult> UpdateScoringAsync(int challengeId, KoHResultType? resultType,
        KoHSettlement? settlement, decimal? highPoints, decimal? lowPoints, decimal? decay,
        int? rankLimit, CancellationToken token = default);

    /// <summary>
    /// Creates a new reporter token for a live state. Called whenever the live
    /// container is (re)created; there is no manual rotation operation.
    /// </summary>
    Task<string> RotateReporterTokenAsync(KoHGameState state, CancellationToken token = default);
}

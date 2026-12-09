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

/// <summary>
/// Teams that may take part in one reporter session right now.
/// </summary>
public sealed record KoHEligibilitySnapshot(
    Guid SessionId,
    int GameId,
    int ChallengeId,
    string Version,
    IReadOnlyList<int> ParticipationIds);

public enum KoHProxyDecision
{
    /// <summary>
    /// The container is not a KoH container; the regular proxy rules apply.
    /// </summary>
    NotKoH,
    Allowed,
    Denied
}

/// <summary>
/// Result of authorizing a proxied connection to a KoH container.
/// </summary>
public sealed record KoHProxyAccess(
    KoHProxyDecision Decision,
    bool IsTest,
    Guid SessionId,
    int GameId,
    int ChallengeId,
    int ParticipationId)
{
    public static readonly KoHProxyAccess NotKoH = new(KoHProxyDecision.NotKoH, false, Guid.Empty, 0, 0, 0);
    public static readonly KoHProxyAccess Denied = new(KoHProxyDecision.Denied, false, Guid.Empty, 0, 0, 0);
}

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
    /// Authenticates a reporter and returns the teams it may currently admit.
    /// Null when the reporter token is no longer valid.
    /// </summary>
    Task<KoHEligibilitySnapshot?> GetEligibilitySnapshotAsync(string? authorization,
        CancellationToken token = default);

    /// <summary>
    /// Decides whether a team token may open a proxied connection to a container.
    /// </summary>
    Task<KoHProxyAccess> AuthorizeProxyAsync(Guid containerId, string? teamToken,
        CancellationToken token = default);

    /// <summary>
    /// Re-checks an allowed proxied connection (team still eligible, challenge
    /// still enabled, test session still open).
    /// </summary>
    Task<bool> IsProxyAccessValidAsync(KoHProxyAccess access, CancellationToken token = default);

    /// <summary>
    /// Whether a container is the live container of a KoH challenge.
    /// </summary>
    Task<bool> IsLiveKoHContainerAsync(Guid containerId, CancellationToken token = default);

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
        int? rankLimit, bool? normalize, decimal? normalizeTarget, CancellationToken token = default);

    /// <summary>
    /// Creates a new reporter token for a live state. Called whenever the live
    /// container is (re)created; there is no manual rotation operation.
    /// </summary>
    Task<string> RotateReporterTokenAsync(KoHGameState state, CancellationToken token = default);
}

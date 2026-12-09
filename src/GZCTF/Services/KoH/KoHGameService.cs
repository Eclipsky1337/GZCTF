using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using GZCTF.Models;
using GZCTF.Models.Data;
using GZCTF.Models.Request.Game;
using GZCTF.Repositories.Interface;
using GZCTF.Services.Cache;
using GZCTF.Utils;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace GZCTF.Services.KoH;

public sealed class KoHGameService(
    AppDbContext db,
    KoHEligibilityService eligibility,
    KoHEligibilityNotifier notifier,
    IDataProtectionProvider dataProtectionProvider,
    CacheHelper cacheHelper,
    ILogger<KoHGameService> logger) : IKoHGameService
{
    private const string DataProtectionPurpose = "GZCTF.KoH.GameReporter.v1";

    private IDataProtector Protector => dataProtectionProvider.CreateProtector(DataProtectionPurpose);

    public async Task<KoHGameServiceResult<KoHTeamVerificationModel>> VerifyTeamAsync(string? authorization,
        KoHTeamVerificationRequest request, CancellationToken token = default)
    {
        var context = await AuthenticateAsync(authorization, token);
        if (context is null)
            return InvalidReporter<KoHTeamVerificationModel>();

        var now = DateTimeOffset.UtcNow;
        if (context.IsTest)
        {
            if (context.TestSession is not { } session || session.ClosedAt is not null || session.ExpiresAt <= now)
                return InvalidReporter<KoHTeamVerificationModel>();
        }
        else
        {
            if (!IsWithinWindow(context.Challenge, now))
                return OutsideWindow<KoHTeamVerificationModel>();
            if (!context.Challenge.IsEnabled)
                return TeamNotEligible<KoHTeamVerificationModel>();
        }

        if (string.IsNullOrWhiteSpace(request.TeamToken))
            return TeamNotEligible<KoHTeamVerificationModel>();

        if (context.IsTest)
        {
            var hash = HashToken(request.TeamToken);
            var testTeam = await db.KoHTestTeams.AsNoTracking()
                .FirstOrDefaultAsync(t => t.SessionId == context.SessionId && t.TokenHash == hash, token);

            return testTeam is null
                ? TeamNotEligible<KoHTeamVerificationModel>()
                : Success<KoHTeamVerificationModel>(new(testTeam.SyntheticParticipationId,
                    testTeam.SyntheticParticipationId, testTeam.TeamName, null));
        }

        var team = await eligibility.ResolveTeamAsync(context.GameId, context.ChallengeId, request.TeamToken,
            token);

        return team is null
            ? TeamNotEligible<KoHTeamVerificationModel>()
            : Success<KoHTeamVerificationModel>(new(team.ParticipationId, team.TeamId, team.TeamName,
                team.DivisionId));
    }

    public async Task<KoHGameServiceResult<KoHGameReportResponse>> ReportAsync(string? authorization,
        string roundId, KoHGameReportRequest request, CancellationToken token = default)
    {
        var context = await AuthenticateAsync(authorization, token);
        if (context is null)
            return InvalidReporter<KoHGameReportResponse>();

        // The backend tells which eligibility list it is working from; shown to admins
        // so they can see whether a ban has reached the game.
        if (!string.IsNullOrEmpty(request.EligibilityVersion))
            notifier.RecordReporterVersion(context.SessionId, request.EligibilityVersion);

        if (!KoHReportReader.TryNormalize(context.ResultType, context.Settlement, roundId, request.Results,
                context.IsTest, out var normalized) || normalized is null)
            return InvalidReport<KoHGameReportResponse>();

        var now = DateTimeOffset.UtcNow;
        if (context.IsTest)
        {
            if (context.TestSession is not { } session || session.ClosedAt is not null || session.ExpiresAt <= now)
                return InvalidReporter<KoHGameReportResponse>();
            if (!await AreTestParticipantsAsync(context.SessionId, normalized.Results, token))
                return TeamNotEligible<KoHGameReportResponse>();
        }
        else
        {
            if (!IsWithinWindow(context.Challenge, now))
                return OutsideWindow<KoHGameReportResponse>();
            if (!context.Challenge.IsEnabled)
                return TeamNotEligible<KoHGameReportResponse>();

            // Only IDs that never belonged to this game are a backend error. Teams that are
            // banned, suspended or cannot view the challenge are kept as reported and
            // filtered when the board is read (see KoHEligibility), so one banned team
            // never blocks the scoring of everyone else, and an unban restores its points.
            if (!await AreGameParticipantsAsync(context.GameId, normalized.Results, token))
                return TeamNotEligible<KoHGameReportResponse>();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(token);

        if (context.IsTest)
        {
            var locked = await db.KoHTestSessions.FromSqlInterpolated(
                    $"SELECT * FROM \"KoHTestSessions\" WHERE \"Id\" = {context.SessionId} FOR UPDATE")
                .SingleOrDefaultAsync(token);

            if (locked is null || locked.ClosedAt is not null || locked.ExpiresAt <= DateTimeOffset.UtcNow)
                return InvalidReporter<KoHGameReportResponse>();
        }
        else
        {
            var locked = await db.KoHGameStates.FromSqlInterpolated(
                    $"SELECT * FROM \"KoHGameStates\" WHERE \"Id\" = {context.SessionId} FOR UPDATE")
                .SingleOrDefaultAsync(token);

            if (locked is null || locked.ReporterRevokedAt is not null)
                return InvalidReporter<KoHGameReportResponse>();
        }

        var unit = await db.KoHUnits
            .FirstOrDefaultAsync(u => u.SessionId == context.SessionId && u.RoundId == roundId, token);

        if (unit is null)
        {
            var unitCount = await db.KoHUnits
                .CountAsync(u => u.SessionId == context.SessionId, token);

            if (unitCount >= Limits.MaxKoHUnitsPerSession)
            {
                logger.LogWarning(
                    "KoH session {SessionId} rejected round {RoundId}: unit limit ({Limit}) reached",
                    context.SessionId, roundId, Limits.MaxKoHUnitsPerSession);
                return InvalidReport<KoHGameReportResponse>();
            }

            var sequence = await db.KoHUnits
                .Where(u => u.SessionId == context.SessionId)
                .MaxAsync(u => (int?)u.Sequence, token) ?? 0;

            unit = new()
            {
                SessionId = context.SessionId,
                IsTest = context.IsTest,
                ChallengeId = context.ChallengeId,
                RoundId = roundId,
                Sequence = sequence + 1,
                FirstAcceptedAt = now,
                LastAcceptedAt = now
            };

            db.KoHUnits.Add(unit);
            await db.SaveChangesAsync(token);
        }

        var existing = await db.KoHReports.AsNoTracking()
            .FirstOrDefaultAsync(r => r.SessionId == context.SessionId &&
                                      r.UnitId == unit.Id &&
                                      r.Revision == request.Revision, token);

        if (existing is not null)
        {
            if (existing.ContentHash != normalized.ContentHash ||
                existing.RawResultsJson != normalized.ResultsJson)
                return RevisionConflict<KoHGameReportResponse>();

            await transaction.CommitAsync(token);
            return Success<KoHGameReportResponse>(new(roundId, request.Revision, "duplicate"));
        }

        var currentRevision = await db.KoHReports
            .Where(r => r.SessionId == context.SessionId && r.UnitId == unit.Id)
            .MaxAsync(r => (int?)r.Revision, token) ?? 0;

        if (request.Revision <= currentRevision)
            return StaleRevision<KoHGameReportResponse>(currentRevision);

        db.KoHReports.Add(new()
        {
            SessionId = context.SessionId,
            IsTest = context.IsTest,
            ChallengeId = context.ChallengeId,
            UnitId = unit.Id,
            Revision = request.Revision,
            ResultType = context.ResultType,
            Settlement = context.Settlement,
            RawResultsJson = normalized.ResultsJson,
            ContentHash = normalized.ContentHash,
            AcceptedAt = now
        });

        unit.LastAcceptedAt = now;

        await db.SaveChangesAsync(token);

        // Keep only the most recent revisions of one unit. The effective (highest)
        // revision is all scoring needs; older revisions are only useful for audit.
        await PruneRevisionsAsync(context.SessionId, unit.Id, token);

        await transaction.CommitAsync(token);

        if (!context.IsTest)
            await InvalidateCachesAsync(context.GameId);

        return Success<KoHGameReportResponse>(new(roundId, request.Revision, "accepted"));
    }

    public async Task<KoHEligibilitySnapshot?> GetEligibilitySnapshotAsync(string? authorization,
        CancellationToken token = default)
    {
        var context = await AuthenticateAsync(authorization, token);
        if (context is null)
            return null;

        int[] ids;
        if (context.IsTest)
        {
            if (context.TestSession is not { IsActive: true })
                return null;

            ids = await db.KoHTestTeams.AsNoTracking()
                .Where(t => t.SessionId == context.SessionId)
                .Select(t => t.SyntheticParticipationId)
                .ToArrayAsync(token);
        }
        else
        {
            ids = [.. await eligibility.GetEligibleAsync(context.GameId, context.ChallengeId, token)];
        }

        Array.Sort(ids);
        return new(context.SessionId, context.GameId, context.ChallengeId, KoHEligibility.ComputeVersion(ids),
            ids);
    }

    public async Task<KoHProxyAccess> AuthorizeProxyAsync(Guid containerId, string? teamToken,
        CancellationToken token = default)
    {
        var live = await db.KoHGameStates.AsNoTracking()
            .Where(s => s.ContainerId == containerId)
            .Select(s => new { s.Id, s.ChallengeId, s.Challenge.GameId, s.Challenge.IsEnabled })
            .FirstOrDefaultAsync(token);

        if (live is not null)
        {
            if (!live.IsEnabled)
                return KoHProxyAccess.Denied;

            var team = await eligibility.ResolveTeamAsync(live.GameId, live.ChallengeId, teamToken, token);
            return team is null
                ? KoHProxyAccess.Denied
                : new(KoHProxyDecision.Allowed, false, live.Id, live.GameId, live.ChallengeId,
                    team.ParticipationId);
        }

        var test = await db.KoHTestSessions.AsNoTracking()
            .Where(s => s.ContainerId == containerId)
            .Select(s => new { s.Id, s.ChallengeId, s.Challenge.GameId, s.ClosedAt, s.ExpiresAt })
            .FirstOrDefaultAsync(token);

        if (test is null)
            return KoHProxyAccess.NotKoH;

        if (test.ClosedAt is not null || test.ExpiresAt <= DateTimeOffset.UtcNow ||
            string.IsNullOrWhiteSpace(teamToken))
            return KoHProxyAccess.Denied;

        var hash = HashToken(teamToken);
        var testTeam = await db.KoHTestTeams.AsNoTracking()
            .Where(t => t.SessionId == test.Id && t.TokenHash == hash)
            .Select(t => (int?)t.SyntheticParticipationId)
            .FirstOrDefaultAsync(token);

        return testTeam is int participationId
            ? new(KoHProxyDecision.Allowed, true, test.Id, test.GameId, test.ChallengeId, participationId)
            : KoHProxyAccess.Denied;
    }

    public async Task<bool> IsProxyAccessValidAsync(KoHProxyAccess access, CancellationToken token = default)
    {
        if (access.Decision != KoHProxyDecision.Allowed)
            return false;

        if (access.IsTest)
            return await db.KoHTestSessions.AsNoTracking()
                .AnyAsync(s => s.Id == access.SessionId && s.ClosedAt == null &&
                               s.ExpiresAt > DateTimeOffset.UtcNow, token);

        var enabled = await db.GameChallenges.AsNoTracking()
            .Where(c => c.Id == access.ChallengeId)
            .Select(c => c.IsEnabled)
            .FirstOrDefaultAsync(token);

        return enabled && await eligibility.IsEligibleAsync(access.GameId, access.ChallengeId,
            access.ParticipationId, token);
    }

    public Task<bool> IsLiveKoHContainerAsync(Guid containerId, CancellationToken token = default) =>
        db.KoHGameStates.AsNoTracking().AnyAsync(s => s.ContainerId == containerId, token);

    public async Task<KoHGameState> EnsureStateAsync(int challengeId, CancellationToken token = default)
    {
        var existing = await db.KoHGameStates
            .FirstOrDefaultAsync(s => s.ChallengeId == challengeId, token);
        if (existing is not null)
            return existing;

        var challenge = await db.GameChallenges.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == challengeId, token)
            ?? throw new InvalidOperationException("The challenge does not exist");

        if (!challenge.Type.IsKingOfTheHill())
            throw new InvalidOperationException("The challenge is not a KoH Game challenge");

        var reporterToken = KoHTokenGenerator.CreateReporterToken();
        var state = new KoHGameState
        {
            ChallengeId = challengeId,
            ReporterTokenHash = HashToken(reporterToken),
            ProtectedReporterToken = Protector.Protect(reporterToken)
        };

        db.KoHGameStates.Add(state);

        try
        {
            await db.SaveChangesAsync(token);
            return state;
        }
        catch (DbUpdateException)
        {
            db.Entry(state).State = EntityState.Detached;

            var conflicting = await db.KoHGameStates
                .FirstOrDefaultAsync(s => s.ChallengeId == challengeId, token);
            if (conflicting is not null)
                return conflicting;

            throw;
        }
    }

    public async Task<KoHScoringUpdateResult> UpdateScoringAsync(int challengeId, KoHResultType? resultType,
        KoHSettlement? settlement, decimal? highPoints, decimal? lowPoints, decimal? decay, int? rankLimit,
        bool? normalize, decimal? normalizeTarget, CancellationToken token = default)
    {
        var state = await EnsureStateAsync(challengeId, token);
        var gameId = await db.GameChallenges
            .Where(c => c.Id == challengeId)
            .Select(c => c.GameId)
            .SingleAsync(token);

        var newResultType = resultType ?? state.ResultType;
        var newSettlement = settlement ?? state.Settlement;
        var newHigh = highPoints ?? state.HighPoints;
        var newLow = lowPoints ?? state.LowPoints;
        var newDecay = decay ?? state.Decay;
        var newRankLimit = rankLimit is 0 ? null : rankLimit ?? state.RankLimit;
        var newNormalize = normalize ?? state.Normalize;
        var newNormalizeTarget = normalizeTarget ?? state.NormalizeTarget;

        if (!KoHScoring.IsValidConfiguration(newHigh, newLow, newDecay, newRankLimit) ||
            !KoHScoring.IsValidNormalizationTarget(newNormalizeTarget))
            return new(null, KoHScoringUpdateStatus.InvalidConfiguration);

        if ((newResultType != state.ResultType || newSettlement != state.Settlement) &&
            await db.KoHReports.AnyAsync(r => r.ChallengeId == challengeId && !r.IsTest, token))
            return new(null, KoHScoringUpdateStatus.ConfigurationLocked);

        var changed = newResultType != state.ResultType ||
                      newSettlement != state.Settlement ||
                      newHigh != state.HighPoints ||
                      newLow != state.LowPoints ||
                      newDecay != state.Decay ||
                      newRankLimit != state.RankLimit ||
                      newNormalize != state.Normalize ||
                      newNormalizeTarget != state.NormalizeTarget;

        if (changed)
        {
            state.ResultType = newResultType;
            state.Settlement = newSettlement;
            state.HighPoints = newHigh;
            state.LowPoints = newLow;
            state.Decay = newDecay;
            state.RankLimit = newRankLimit;
            state.Normalize = newNormalize;
            state.NormalizeTarget = newNormalizeTarget;
            state.ConfigVersion++;
            state.UpdatedAt = DateTimeOffset.UtcNow;

            await db.SaveChangesAsync(token);
            await InvalidateCachesAsync(gameId);
        }

        return new(state, KoHScoringUpdateStatus.Success);
    }

    public async Task<string> RotateReporterTokenAsync(KoHGameState state, CancellationToken token = default)
    {
        var raw = KoHTokenGenerator.CreateReporterToken();

        state.ReporterTokenHash = HashToken(raw);
        state.ProtectedReporterToken = Protector.Protect(raw);
        state.ReporterUpdatedAt = DateTimeOffset.UtcNow;
        state.ReporterRevokedAt = null;
        state.SpecHash = null;

        await db.SaveChangesAsync(token);
        return raw;
    }

    private async Task<ReporterContext?> AuthenticateAsync(string? authorization, CancellationToken token)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var header) ||
            !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(header.Parameter))
            return null;

        var hash = HashToken(header.Parameter);
        var now = DateTimeOffset.UtcNow;

        var state = await db.KoHGameStates.AsNoTracking()
            .Include(s => s.Challenge)
            .ThenInclude(c => c.Game)
            .FirstOrDefaultAsync(s => s.ReporterTokenHash == hash && s.ReporterRevokedAt == null, token);

        if (state is not null && state.Challenge.Type.IsKingOfTheHill())
            return new(false, state.Id, state.ChallengeId, state.Challenge.GameId, state.Challenge,
                state, null, state.ResultType, state.Settlement);

        var testSession = await db.KoHTestSessions.AsNoTracking()
            .Include(s => s.Challenge)
            .ThenInclude(c => c.Game)
            .FirstOrDefaultAsync(s => s.ReporterTokenHash == hash &&
                                      s.ClosedAt == null &&
                                      s.ExpiresAt > now, token);

        if (testSession is not null && testSession.Challenge.Type.IsKingOfTheHill())
            return new(true, testSession.Id, testSession.ChallengeId, testSession.Challenge.GameId,
                testSession.Challenge, null, testSession, testSession.ResultType, testSession.Settlement);

        return null;
    }

    private async Task<bool> AreGameParticipantsAsync(int gameId, IReadOnlyList<KoHRawResult> results,
        CancellationToken token)
    {
        if (results.Count == 0)
            return true;

        var participationIds = results.Select(r => r.ParticipationId).Distinct().ToArray();
        var count = await db.Participations.AsNoTracking()
            .CountAsync(p => p.GameId == gameId && participationIds.Contains(p.Id), token);

        return count == participationIds.Length;
    }

    private async Task<bool> AreTestParticipantsAsync(Guid sessionId, IReadOnlyList<KoHRawResult> results,
        CancellationToken token)
    {
        if (results.Count == 0)
            return true;

        var participationIds = results.Select(r => r.ParticipationId).Distinct().ToArray();
        var count = await db.KoHTestTeams.AsNoTracking()
            .CountAsync(t => t.SessionId == sessionId &&
                             participationIds.Contains(t.SyntheticParticipationId), token);

        return count == participationIds.Length;
    }

    private async Task PruneRevisionsAsync(Guid sessionId, long unitId, CancellationToken token)
    {
        var staleReportIds = await db.KoHReports
            .Where(r => r.SessionId == sessionId && r.UnitId == unitId)
            .OrderByDescending(r => r.Revision)
            .Skip(Limits.MaxKoHRevisionsPerUnit)
            .Select(r => r.Id)
            .ToListAsync(token);

        if (staleReportIds.Count == 0)
            return;

        await db.KoHReports
            .Where(r => staleReportIds.Contains(r.Id))
            .ExecuteDeleteAsync(token);
    }

    private async Task InvalidateCachesAsync(int gameId)
    {
        try
        {
            await cacheHelper.RemoveAsync(CacheKey.KoHScoreboard(gameId), CancellationToken.None);
            await cacheHelper.RemoveAsync(CacheKey.KoHTimeline(gameId), CancellationToken.None);
            await cacheHelper.RemoveAsync(CacheKey.TotalScoreboard(gameId), CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "KoH report was accepted but scoreboard cache invalidation failed");
        }
    }

    private static bool IsWithinWindow(GameChallenge challenge, DateTimeOffset now)
    {
        var end = challenge.Game.EndTimeUtc;
        if (challenge.DeadlineUtc is { } deadline && deadline < end)
            end = deadline;

        return now >= challenge.Game.StartTimeUtc && now < end;
    }

    private static string HashToken(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static KoHGameServiceResult<T> Success<T>(T data) => KoHGameServiceResult<T>.Success(data);

    private static KoHGameServiceResult<T> InvalidReporter<T>() =>
        KoHGameServiceResult<T>.Failure("invalid_reporter_token", StatusCodes.Status401Unauthorized);

    private static KoHGameServiceResult<T> InvalidReport<T>() =>
        KoHGameServiceResult<T>.Failure("invalid_report", StatusCodes.Status400BadRequest);

    private static KoHGameServiceResult<T> TeamNotEligible<T>() =>
        KoHGameServiceResult<T>.Failure("team_not_eligible", StatusCodes.Status403Forbidden);

    private static KoHGameServiceResult<T> OutsideWindow<T>() =>
        KoHGameServiceResult<T>.Failure("outside_scoring_window", StatusCodes.Status403Forbidden);

    private static KoHGameServiceResult<T> RevisionConflict<T>() =>
        KoHGameServiceResult<T>.Failure("revision_conflict", StatusCodes.Status409Conflict);

    private static KoHGameServiceResult<T> StaleRevision<T>(int currentRevision) =>
        KoHGameServiceResult<T>.Failure("stale_revision", StatusCodes.Status409Conflict, currentRevision);

    private sealed record ReporterContext(
        bool IsTest,
        Guid SessionId,
        int ChallengeId,
        int GameId,
        GameChallenge Challenge,
        KoHGameState? State,
        KoHTestSession? TestSession,
        KoHResultType ResultType,
        KoHSettlement Settlement);
}

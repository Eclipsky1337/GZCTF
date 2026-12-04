using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    IDivisionRepository divisionRepository,
    IDataProtectionProvider dataProtectionProvider,
    CacheHelper cacheHelper,
    ILogger<KoHGameService> logger) : IKoHGameService
{
    private const string DataProtectionPurpose = "GZCTF.KoH.GameReporter.v1";
    private const string SnapshotRoundId = "main";

    private IDataProtector Protector => dataProtectionProvider.CreateProtector(DataProtectionPurpose);

    public async Task<KoHGameServiceResult<KoHTeamVerificationModel>> VerifyTeamAsync(string? authorization,
        KoHTeamVerificationRequest request, CancellationToken token = default)
    {
        var run = await AuthenticateAsync(authorization, token);
        if (run is null)
            return InvalidReporter<KoHTeamVerificationModel>();

        if (!IsWithinScoringWindow(run.Challenge, DateTimeOffset.UtcNow))
            return OutsideWindow<KoHTeamVerificationModel>();

        if (string.IsNullOrWhiteSpace(request.TeamToken) || !run.Challenge.IsEnabled)
            return TeamNotEligible<KoHTeamVerificationModel>();

        var participation = await db.Participations.AsNoTracking()
            .Where(p => p.GameId == run.Challenge.GameId && p.Token == request.TeamToken &&
                        p.Status == ParticipationStatus.Accepted)
            .Select(p => new { p.Id, p.TeamId, p.Team.Name, p.DivisionId })
            .FirstOrDefaultAsync(token);

        if (participation is null || !await HasChallengeAccess(participation.DivisionId, run.ChallengeId, token))
            return TeamNotEligible<KoHTeamVerificationModel>();

        return KoHGameServiceResult<KoHTeamVerificationModel>.Success(
            new(participation.Id, participation.TeamId, participation.Name, participation.DivisionId));
    }

    public async Task<KoHGameServiceResult<KoHGameReportResponse>> ReportAsync(string? authorization, string roundId,
        KoHGameReportRequest request, CancellationToken token = default)
    {
        var authenticated = await AuthenticateAsync(authorization, token);
        if (authenticated is null)
            return InvalidReporter<KoHGameReportResponse>();

        var normalized = Normalize(authenticated, roundId, request);
        if (normalized is null)
            return InvalidReport<KoHGameReportResponse>();

        await using var transaction = await db.Database.BeginTransactionAsync(token);

        var lockedChallenge = await LockChallengeAsync(authenticated.ChallengeId, token);
        if (lockedChallenge is null || lockedChallenge.Type != ChallengeType.KingOfTheHill ||
            lockedChallenge.KoHMode != KoHMode.Game || lockedChallenge.CurrentKoHGameRunId != authenticated.Id)
            return InvalidReporter<KoHGameReportResponse>();

        var run = await LockRunAsync(authenticated.Id, token);
        if (run is null || run.ReplacedAt is not null || run.ReporterRevokedAt is not null)
            return InvalidReporter<KoHGameReportResponse>();

        var existing = await db.KoHGameReports.AsNoTracking().FirstOrDefaultAsync(r =>
            r.RunId == run.Id && r.RoundId == roundId && r.Revision == request.Revision, token);

        var currentRevision = await db.KoHGameReports.AsNoTracking()
            .Where(r => r.RunId == run.Id && r.RoundId == roundId)
            .MaxAsync(r => (int?)r.Revision, token) ?? 0;

        if (existing is not null)
        {
            // Carry the current revision so a backend that lost its counter can resume right after it
            if (existing.ContentHash != normalized.ContentHash || existing.ResultsJson != normalized.ResultsJson)
                return KoHGameServiceResult<KoHGameReportResponse>.Failure("revision_conflict",
                    StatusCodes.Status409Conflict, currentRevision);

            return KoHGameServiceResult<KoHGameReportResponse>.Success(
                new(roundId, request.Revision, "duplicate"));
        }

        if (request.Revision <= currentRevision)
            return KoHGameServiceResult<KoHGameReportResponse>.Failure("stale_revision",
                StatusCodes.Status409Conflict, currentRevision);

        var challenge = await db.GameChallenges.AsNoTracking()
            .Select(c => new { c.Id, c.GameId, c.IsEnabled, c.DeadlineUtc, c.Game.StartTimeUtc, c.Game.EndTimeUtc })
            .FirstOrDefaultAsync(c => c.Id == run.ChallengeId, token);

        if (challenge is null)
            return InvalidReporter<KoHGameReportResponse>();

        var now = DateTimeOffset.UtcNow;
        if (now < challenge.StartTimeUtc || now >= EffectiveDeadline(challenge.EndTimeUtc, challenge.DeadlineUtc))
            return OutsideWindow<KoHGameReportResponse>();

        if (!challenge.IsEnabled || !await AreParticipantsEligible(challenge.GameId, challenge.Id,
                normalized.Results.Select(r => r.ParticipationId).ToArray(), token))
            return TeamNotEligible<KoHGameReportResponse>();

        if (!await IsWithinTotalRange(run.Id, roundId, normalized.Results, token))
            return InvalidReport<KoHGameReportResponse>();

        db.KoHGameReports.Add(new()
        {
            RunId = run.Id,
            RoundId = roundId,
            Revision = request.Revision,
            ResultsJson = normalized.ResultsJson,
            ContentHash = normalized.ContentHash,
            AcceptedAt = now
        });

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);

        try
        {
            await cacheHelper.RemoveAsync(CacheKey.KoHScoreboard(challenge.GameId), token);
            await cacheHelper.RemoveAsync(CacheKey.KoHTimeline(challenge.GameId), token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "KoH Game report was accepted but scoreboard cache invalidation failed");
        }

        return KoHGameServiceResult<KoHGameReportResponse>.Success(
            new(roundId, request.Revision, "accepted"));
    }

    public Task<KoHGameRun> EnsureRunAsync(int challengeId, CancellationToken token = default) =>
        CreateRunAsync(challengeId, false, token);

    public Task<KoHGameRun> ResetRunAsync(int challengeId, CancellationToken token = default) =>
        CreateRunAsync(challengeId, true, token);

    private async Task<KoHGameRun> CreateRunAsync(int challengeId, bool reset, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var challenge = await LockChallengeAsync(challengeId, token);

        if (challenge is null || challenge.Type != ChallengeType.KingOfTheHill || challenge.KoHMode != KoHMode.Game)
            throw new InvalidOperationException("The challenge is not a KoH Game challenge");

        if (!reset && challenge.CurrentKoHGameRunId is Guid currentId)
            return await db.KoHGameRuns.SingleAsync(r => r.Id == currentId, token);

        if (!KoHGameScoring.IsValidConfiguration(challenge))
            throw new InvalidOperationException("Invalid KoH Game scoring configuration");

        var now = DateTimeOffset.UtcNow;
        if (challenge.CurrentKoHGameRunId is Guid oldId)
        {
            var old = await db.KoHGameRuns.SingleOrDefaultAsync(r => r.Id == oldId, token);
            if (old is not null)
            {
                old.ReplacedAt = now;
                old.ReporterRevokedAt = now;
            }
        }

        var run = NewRun(challenge, now);
        db.KoHGameRuns.Add(run);
        challenge.CurrentKoHGameRun = run;
        challenge.CurrentKoHGameRunId = run.Id;

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return run;
    }

    public async Task<string> RotateReporterAsync(int challengeId, CancellationToken token = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var challenge = await LockChallengeAsync(challengeId, token);

        if (challenge is null || challenge.Type != ChallengeType.KingOfTheHill || challenge.KoHMode != KoHMode.Game)
            throw new InvalidOperationException("The challenge is not a KoH Game challenge");

        KoHGameRun run;
        if (challenge.CurrentKoHGameRunId is Guid id)
        {
            run = await LockRunAsync(id, token)
                  ?? throw new InvalidOperationException("The current KoH Game run no longer exists");
            if (run.ReplacedAt is not null)
                throw new InvalidOperationException("The current KoH Game run has been archived");
        }
        else
        {
            if (!KoHGameScoring.IsValidConfiguration(challenge))
                throw new InvalidOperationException("Invalid KoH Game scoring configuration");

            run = NewRun(challenge, DateTimeOffset.UtcNow);
            db.KoHGameRuns.Add(run);
            challenge.CurrentKoHGameRun = run;
            challenge.CurrentKoHGameRunId = run.Id;
        }

        var raw = KoHTokenGenerator.CreateReporterToken();
        run.ReporterTokenHash = HashToken(raw);
        run.ProtectedReporterToken = Protector.Protect(raw);
        run.ReporterRevokedAt = null;
        run.ReporterUpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return raw;
    }

    public async Task RevokeReporterAsync(int challengeId, CancellationToken token = default)
    {
        var challenge = await db.GameChallenges.AsNoTracking()
            .Select(c => new { c.Id, c.CurrentKoHGameRunId })
            .FirstOrDefaultAsync(c => c.Id == challengeId, token);

        if (challenge?.CurrentKoHGameRunId is not Guid runId)
            return;

        var run = await db.KoHGameRuns.SingleOrDefaultAsync(r => r.Id == runId, token);
        if (run is not null)
        {
            run.ReporterRevokedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(token);
        }
    }

    public string GetReporterToken(KoHGameRun run) => Protector.Unprotect(run.ProtectedReporterToken);

    public async Task<bool> PrepareModeChangeAsync(GameChallenge challenge, KoHMode? newMode,
        CancellationToken token = default)
    {
        if (newMode is null || newMode == challenge.KoHMode || challenge.Type != ChallengeType.KingOfTheHill)
            return true;

        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(token)
            : null;
        await LockChallengeAsync(challenge.Id, token);

        var hasClassicHistory = await db.KoHControlResults.AnyAsync(r => r.ChallengeId == challenge.Id, token);
        var hasGameHistory = await db.KoHGameReports.AnyAsync(r => r.Run.ChallengeId == challenge.Id, token);
        if (hasClassicHistory || hasGameHistory)
        {
            if (transaction is not null)
                await transaction.CommitAsync(token);
            return false;
        }

        if (challenge.CurrentKoHGameRunId is Guid runId)
        {
            var run = await db.KoHGameRuns.SingleOrDefaultAsync(r => r.Id == runId, token);
            if (run is not null)
            {
                run.ReplacedAt = DateTimeOffset.UtcNow;
                run.ReporterRevokedAt = run.ReplacedAt;
            }

            challenge.CurrentKoHGameRun = null;
            challenge.CurrentKoHGameRunId = null;
        }

        if (transaction is not null)
            await transaction.CommitAsync(token);
        return true;
    }

    private async Task<KoHGameRun?> AuthenticateAsync(string? authorization, CancellationToken token)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var header) ||
            !header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(header.Parameter))
            return null;

        var hash = HashToken(header.Parameter);
        var run = await db.KoHGameRuns.AsNoTracking()
            .Include(r => r.Challenge)
            .ThenInclude(c => c.Game)
            .FirstOrDefaultAsync(r => r.ReporterTokenHash == hash, token);

        return run is not null && await IsCurrentRunAsync(run, token) ? run : null;
    }

    private async Task<bool> IsCurrentRunAsync(KoHGameRun run, CancellationToken token)
    {
        if (run.ReporterRevokedAt is not null || run.ReplacedAt is not null)
            return false;

        return await db.GameChallenges.AsNoTracking().AnyAsync(c => c.Id == run.ChallengeId &&
            c.Type == ChallengeType.KingOfTheHill && c.KoHMode == KoHMode.Game &&
            c.CurrentKoHGameRunId == run.Id, token);
    }

    private async Task<KoHGameRun?> LockRunAsync(Guid id, CancellationToken token) =>
        await db.KoHGameRuns.FromSqlInterpolated(
            $"SELECT * FROM \"KoHGameRuns\" WHERE \"Id\" = {id} FOR UPDATE")
            .SingleOrDefaultAsync(token);

    private async Task<GameChallenge?> LockChallengeAsync(int challengeId, CancellationToken token) =>
        await db.GameChallenges.FromSqlInterpolated(
            $"SELECT *, \"xmin\" FROM \"GameChallenges\" WHERE \"Id\" = {challengeId} FOR UPDATE")
            .SingleOrDefaultAsync(token);

    private static NormalizedReport? Normalize(KoHGameRun run, string roundId, KoHGameReportRequest request)
    {
        if (request.Revision <= 0 || request.Results is null ||
            request.Results.Count > Limits.MaxKoHGameReportResults ||
            !KoHGameScoring.IsValidRoundId(roundId) ||
            (run.Settlement == KoHGameSettlement.Snapshot && roundId != SnapshotRoundId))
            return null;

        var results = new List<KoHGameScoredResult>(request.Results.Count);
        var participationIds = new HashSet<int>();

        foreach (var item in request.Results)
        {
            if (item.ParticipationId <= 0 || !participationIds.Add(item.ParticipationId))
                return null;

            KoHGameScoredResult result;
            if (run.ResultType == KoHGameResultType.Rank)
            {
                if (item.Rank is not > 0 || item.Score is not null)
                    return null;

                result = new()
                {
                    ParticipationId = item.ParticipationId,
                    Rank = item.Rank,
                    Points = KoHGameScoring.CalculateRankPoints(item.Rank.Value, run)
                };
            }
            else
            {
                if (item.Score is not decimal score || item.Rank is not null ||
                    Math.Abs(score) > KoHGameScoring.MaxAbsolutePoints || !KoHGameScoring.HasValidPrecision(score))
                    return null;

                result = new()
                {
                    ParticipationId = item.ParticipationId,
                    Score = KoHGameScoring.Normalize(score),
                    Points = KoHGameScoring.Normalize(score)
                };
            }

            results.Add(result);
        }

        results.Sort((a, b) => a.ParticipationId.CompareTo(b.ParticipationId));
        var json = JsonSerializer.Serialize(results, AppJsonSerializerContext.Default.ListKoHGameScoredResult);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return new(json, hash, results);
    }

    private async Task<bool> AreParticipantsEligible(int gameId, int challengeId, int[] participationIds,
        CancellationToken token)
    {
        if (participationIds.Length == 0)
            return true;

        var participants = await db.Participations.AsNoTracking()
            .Where(p => p.GameId == gameId && p.Status == ParticipationStatus.Accepted &&
                        participationIds.Contains(p.Id))
            .Select(p => new { p.Id, p.DivisionId })
            .ToListAsync(token);

        if (participants.Count != participationIds.Distinct().Count())
            return false;

        foreach (var division in participants.GroupBy(p => p.DivisionId))
            if (!await HasChallengeAccess(division.Key, challengeId, token))
                return false;

        return true;
    }

    private async Task<bool> HasChallengeAccess(int? divisionId, int challengeId, CancellationToken token) =>
        (await divisionRepository.GetPermission(divisionId, challengeId, token)).HasFlag(GamePermission.ViewChallenge);

    private async Task<bool> IsWithinTotalRange(Guid runId, string roundId, List<KoHGameScoredResult> pending,
        CancellationToken token)
    {
        var affected = pending.Select(r => r.ParticipationId).ToHashSet();
        var totals = affected.ToDictionary(id => id, _ => 0.0000m);
        var reports = await db.KoHGameReports.AsNoTracking()
            .Where(r => r.RunId == runId && r.RoundId != roundId)
            .Select(r => new { r.RoundId, r.Revision, r.ResultsJson })
            .ToListAsync(token);

        var effectiveJson = reports.GroupBy(r => r.RoundId)
            .Select(g => g.OrderByDescending(r => r.Revision).First().ResultsJson);

        try
        {
            foreach (var json in effectiveJson)
            {
                var results = JsonSerializer.Deserialize(json,
                    AppJsonSerializerContext.Default.ListKoHGameScoredResult) ?? [];
                foreach (var result in results)
                    if (totals.TryGetValue(result.ParticipationId, out var total))
                        totals[result.ParticipationId] = checked(total + result.Points);
            }

            foreach (var result in pending)
                totals[result.ParticipationId] = checked(totals[result.ParticipationId] + result.Points);
        }
        catch (OverflowException)
        {
            return false;
        }

        return totals.Values.All(total => Math.Abs(total) <= KoHGameScoring.MaxAbsoluteTotal);
    }

    private static bool IsWithinScoringWindow(GameChallenge challenge, DateTimeOffset now) =>
        now >= challenge.Game.StartTimeUtc && now < EffectiveDeadline(challenge.Game.EndTimeUtc, challenge.DeadlineUtc);

    private static DateTimeOffset EffectiveDeadline(DateTimeOffset gameEnd, DateTimeOffset? challengeDeadline) =>
        challengeDeadline is { } deadline && deadline < gameEnd ? deadline : gameEnd;

    private KoHGameRun NewRun(GameChallenge challenge, DateTimeOffset now)
    {
        var rawToken = KoHTokenGenerator.CreateReporterToken();
        return new()
        {
            ChallengeId = challenge.Id,
            ResultType = challenge.KoHGameResultType,
            Settlement = challenge.KoHGameSettlement,
            HighPoints = KoHGameScoring.Normalize(challenge.KoHGameHighPoints),
            LowPoints = KoHGameScoring.Normalize(challenge.KoHGameLowPoints),
            Decay = KoHGameScoring.Normalize(challenge.KoHGameDecay),
            RankLimit = challenge.KoHGameRankLimit,
            ReporterTokenHash = HashToken(rawToken),
            ProtectedReporterToken = Protector.Protect(rawToken),
            CreatedAt = now,
            ReporterUpdatedAt = now
        };
    }

    private static string HashToken(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static KoHGameServiceResult<T> InvalidReporter<T>() =>
        KoHGameServiceResult<T>.Failure("invalid_reporter_token", StatusCodes.Status401Unauthorized);

    private static KoHGameServiceResult<T> InvalidReport<T>() =>
        KoHGameServiceResult<T>.Failure("invalid_report", StatusCodes.Status400BadRequest);

    private static KoHGameServiceResult<T> TeamNotEligible<T>() =>
        KoHGameServiceResult<T>.Failure("team_not_eligible", StatusCodes.Status403Forbidden);

    private static KoHGameServiceResult<T> OutsideWindow<T>() =>
        KoHGameServiceResult<T>.Failure("outside_scoring_window", StatusCodes.Status403Forbidden);

    private sealed record NormalizedReport(string ResultsJson, string ContentHash, List<KoHGameScoredResult> Results);
}

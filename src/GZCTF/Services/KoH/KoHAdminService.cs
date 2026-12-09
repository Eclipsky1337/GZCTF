using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Data;
using GZCTF.Models.Internal;
using GZCTF.Models.Request.Edit;
using GZCTF.Models.Request.Game;
using GZCTF.Services.Cache;
using GZCTF.Services.Container.Manager;
using GZCTF.Utils;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GZCTF.Services.KoH;

public sealed class KoHAdminService(
    AppDbContext db,
    IContainerManager containerManager,
    IKoHGameRuntime runtime,
    KoHScoreboardService scoreboardService,
    KoHEligibilityService eligibility,
    KoHEligibilityNotifier notifier,
    KoHEngine engine,
    CacheHelper cacheHelper,
    IOptions<KoHGameConfig> options,
    IDataProtectionProvider dataProtectionProvider,
    ILogger<KoHAdminService> logger)
{
    private const string TestReporterPurpose = "GZCTF.KoH.TestReporter.v1";
    private const string TestTeamPurpose = "GZCTF.KoH.TestTeam.v1";

    // Test participation IDs must be positive: the game SDK shipped in challenge containers
    // rejects non-positive participation IDs. They never collide with live reports because
    // test reports are validated against the session's teams and excluded from scoreboards.
    private const int TestParticipationIdBase = 1_000_000_000;

    private IDataProtector TestReporterProtector => dataProtectionProvider.CreateProtector(TestReporterPurpose);
    private IDataProtector TestTeamProtector => dataProtectionProvider.CreateProtector(TestTeamPurpose);

    public async Task<KoHAdminStateModel> GetGameStateAsync(Game game, CancellationToken token = default)
    {
        var board = await scoreboardService.GetScoreboardAsync(game, token);

        var challenges = await db.GameChallenges.AsNoTracking().IgnoreAutoIncludes()
            .Include(c => c.KoHState)
            .ThenInclude(s => s!.Container)
            .Where(c => c.GameId == game.Id && c.Type == ChallengeType.KingOfTheHill)
            .OrderBy(c => c.Category)
            .ThenBy(c => c.Id)
            .ToListAsync(token);

        var challengeIds = challenges.Select(c => c.Id).ToArray();

        var reports = challengeIds.Length == 0
            ? []
            : await db.KoHReports.AsNoTracking()
                .Where(r => challengeIds.Contains(r.ChallengeId))
                .Select(r => new ReportRow(r.ChallengeId, r.IsTest, r.SessionId, r.UnitId, r.Unit.Sequence,
                    r.Unit.RoundId, r.Revision, r.ResultType, r.Settlement, r.AcceptedAt, r.RawResultsJson))
                .ToListAsync(token);

        var sessions = challengeIds.Length == 0
            ? []
            : await db.KoHTestSessions.AsNoTracking().IgnoreAutoIncludes()
                .Include(s => s.Teams)
                .Include(s => s.Container)
                .Where(s => challengeIds.Contains(s.ChallengeId) &&
                            s.ClosedAt == null && s.ResourcesDeletedAt == null)
                .OrderByDescending(s => s.CreatedAt)
                .ToListAsync(token);

        var now = DateTimeOffset.UtcNow;
        var gameEnded = game.EndTimeUtc < now;

        // All participations, so admins can see the names of teams whose results are ignored.
        var participantNames = await db.Participations.AsNoTracking()
            .Where(p => p.GameId == game.Id)
            .Select(p => new { p.Id, TeamName = p.Team.Name })
            .ToDictionaryAsync(p => p.Id, p => p.TeamName, token);

        var eligible = await eligibility.GetEligibleAsync(game.Id, challengeIds, token);

        return new()
        {
            GameEnded = gameEnded,
            CanCleanupResources = gameEnded && challenges.Any(c => c.KoHState is { ResourcesDeletedAt: null }),
            Challenges = challenges
                .Select(challenge =>
                    BuildChallenge(challenge, reports, sessions, participantNames,
                        eligible.GetValueOrDefault(challenge.Id) ?? [], game.EndTimeUtc, now))
                .ToList(),
            Teams = board.Teams,
            Divisions = board.Divisions
        };
    }

    public Task<bool> HasCleanedResourcesAsync(int gameId, CancellationToken token = default) =>
        db.KoHGameStates.AnyAsync(s => s.Challenge.GameId == gameId && s.ResourcesDeletedAt != null, token);

    public async Task<KoHAdminChallengeModel?> GetChallengeAsync(Game game, int challengeId,
        CancellationToken token = default)
    {
        var state = await GetGameStateAsync(game, token);
        return state.Challenges.FirstOrDefault(c => c.ChallengeId == challengeId);
    }

    /// <summary>
    /// Restarts the live container while keeping the volume. The engine rotates the
    /// reporter credential when it creates the replacement container.
    /// </summary>
    public async Task RestartContainerAsync(KoHGameState state, CancellationToken token = default)
    {
        await DestroyLiveContainerAsync(state, token);
        state.SpecHash = null;
        await db.SaveChangesAsync(token);
    }

    /// <summary>
    /// Resets the game: deletes the volume/Secret and all live reports/points.
    /// Must only be called while the challenge is disabled or the game has ended.
    /// Test sessions and their data are intentionally left untouched.
    /// </summary>
    public async Task ResetGameAsync(GameChallenge challenge, KoHGameState state,
        CancellationToken token = default)
    {
        await DestroyLiveContainerAsync(state, token);
        await runtime.DeleteCredentialAsync(state.ChallengeId, state.Id, false, token);
        await runtime.DeleteVolumeAsync(state.ChallengeId, state.Id, false, token);

        await db.KoHReports.Where(r => r.ChallengeId == challenge.Id && !r.IsTest)
            .ExecuteDeleteAsync(token);
        await db.KoHUnits.Where(u => u.ChallengeId == challenge.Id && !u.IsTest)
            .ExecuteDeleteAsync(token);

        // Mark the reset as complete so the engine is allowed to create a fresh volume,
        // including when the game is reopened afterwards.
        state.ResourcesDeletedAt = null;
        state.ResourcesCleanupAfter = null;
        await db.SaveChangesAsync(token);

        await InvalidateCachesAsync(challenge.GameId, token);
    }

    /// <summary>
    /// Deletes live volumes/Secrets of every KoH challenge in a finished game.
    /// Reports, points and test sessions are kept.
    /// </summary>
    public async Task<int> CleanupGameResourcesAsync(Game game, CancellationToken token = default)
    {
        var states = await db.KoHGameStates
            .Include(s => s.Container)
            .Include(s => s.Challenge)
            .Where(s => s.Challenge.GameId == game.Id &&
                        s.Challenge.Type == ChallengeType.KingOfTheHill &&
                        s.ResourcesDeletedAt == null)
            .ToListAsync(token);

        foreach (var state in states)
        {
            await DestroyLiveContainerAsync(state, token);
            await runtime.DeleteCredentialAsync(state.ChallengeId, state.Id, false, token);
            await runtime.DeleteVolumeAsync(state.ChallengeId, state.Id, false, token);

            state.ResourcesDeletedAt = DateTimeOffset.UtcNow;
            state.ResourcesCleanupAfter = null;
        }

        await db.SaveChangesAsync(token);
        return states.Count;
    }

    public async Task<KoHTestSessionModel> CreateTestSessionAsync(GameChallenge challenge, KoHGameState state,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(challenge.ContainerImage))
            throw new InvalidOperationException("The challenge has no container image");

        var now = DateTimeOffset.UtcNow;
        var ttl = TimeSpan.FromMinutes(Math.Max(1, options.Value.TestSessionTtlMinutes));

        var active = await db.KoHTestSessions
            .Where(s => s.ChallengeId == challenge.Id && s.ClosedAt == null)
            .ToListAsync(token);

        foreach (var old in active)
            old.ClosedAt = now;

        if (active.Count > 0)
            await db.SaveChangesAsync(token);

        var reporterToken = KoHTokenGenerator.CreateReporterToken();
        var session = new KoHTestSession
        {
            ChallengeId = challenge.Id,
            ResultType = state.ResultType,
            Settlement = state.Settlement,
            ReporterTokenHash = HashToken(reporterToken),
            ProtectedReporterToken = TestReporterProtector.Protect(reporterToken),
            CreatedAt = now,
            ExpiresAt = now.Add(ttl)
        };

        for (var i = 1; i <= 3; i++)
        {
            var raw = KoHTokenGenerator.CreateTestTeamToken();
            session.Teams.Add(new()
            {
                SessionId = session.Id,
                SyntheticParticipationId = TestParticipationIdBase + i,
                TeamName = $"Debug Team {i}",
                TokenHash = HashToken(raw),
                ProtectedToken = TestTeamProtector.Protect(raw)
            });
        }

        db.KoHTestSessions.Add(session);
        await db.SaveChangesAsync(token);

        try
        {
            var resources = await runtime.PrepareAsync(challenge.Id, session.Id, true, reporterToken,
                challenge.StorageLimit ?? 256, token);

            var environment = new Dictionary<string, string>
            {
                ["GZCTF_KOH_API_BASE"] = options.Value.ApiBase.TrimEnd('/'),
                ["GZCTF_KOH_RESULT_TYPE"] = session.ResultType.ToString().ToLowerInvariant(),
                ["GZCTF_KOH_SETTLEMENT"] = session.Settlement.ToString(),
                ["GZCTF_KOH_DATA_DIR"] = resources.MountPath
            };

            var secretEnvironment = new List<ContainerSecretEnvironment>();
            if (resources.SecretName is null)
                environment["GZCTF_KOH_REPORTER_TOKEN"] = reporterToken;
            else
                secretEnvironment.Add(new("GZCTF_KOH_REPORTER_TOKEN", resources.SecretName,
                    KoHRunnerConstants.GameReporterSecretKey));

            var container = await containerManager.CreateContainerAsync(new()
            {
                Name = KoHRunnerConstants.TestContainerName(session.Id),
                Image = challenge.ContainerImage,
                TeamId = $"koh-test-{session.Id:N}",
                UserId = Guid.Empty,
                ChallengeId = challenge.Id,
                GameId = challenge.GameId,
                ExposedPort = challenge.ExposePort ?? 80,
                CPUCount = challenge.CPUCount ?? 1,
                MemoryLimit = challenge.MemoryLimit ?? 128,
                StorageLimit = challenge.StorageLimit ?? 256,
                NetworkMode = resources.NetworkMode,
                EnableTrafficCapture = false,
                Role = KoHRunnerConstants.TestRole,
                UseClusterFirstDns = true,
                EnvironmentVariables = environment,
                SecretEnvironmentVariables = secretEnvironment,
                PersistentVolume = new(resources.VolumeName, resources.MountPath)
            }, token);

            if (container is null)
                throw new InvalidOperationException("Failed to create the test container");

            container.ExpectStopAt = session.ExpiresAt;
            db.Containers.Add(container);
            session.Container = container;
            session.ContainerId = container.Id;
            session.SpecHash = ComputeSpecHash(challenge, session.ResultType, session.Settlement);
            await db.SaveChangesAsync(token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogErrorMessage(e, $"Failed to create KoH test session for challenge {challenge.Id}");
            throw;
        }

        return BuildTestSessionModel(session);
    }

    public async Task CleanupChallengeResourcesAsync(int challengeId, CancellationToken token = default)
    {
        var state = await db.KoHGameStates
            .Include(s => s.Container)
            .Include(s => s.Challenge)
            .FirstOrDefaultAsync(s => s.ChallengeId == challengeId, token);

        if (state is not null)
            await ResetGameAsync(state.Challenge, state, token);

        var sessions = await db.KoHTestSessions
            .Include(s => s.Container)
            .Where(s => s.ChallengeId == challengeId && s.ResourcesDeletedAt == null)
            .ToListAsync(token);

        foreach (var session in sessions)
            await DeleteTestSessionAsync(session, token);
    }

    public async Task<bool> CloseActiveTestSessionAsync(int challengeId, CancellationToken token = default)
    {
        var session = await db.KoHTestSessions
            .Include(s => s.Container)
            .Where(s => s.ChallengeId == challengeId &&
                        s.ClosedAt == null && s.ResourcesDeletedAt == null)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(token);

        if (session is null)
            return false;

        await DeleteTestSessionAsync(session, token);
        return true;
    }

    public async Task DeleteTestSessionAsync(KoHTestSession session, CancellationToken token = default)
    {
        var now = DateTimeOffset.UtcNow;

        if (session.Container is { } container)
        {
            try
            {
                await containerManager.DestroyContainerAsync(container, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogDebug(e, "KoH: failed to destroy test container {Container}", container.ContainerId);
            }

            db.Containers.Remove(container);
            session.Container = null;
            session.ContainerId = null;
        }

        await db.KoHReports.Where(r => r.SessionId == session.Id && r.IsTest)
            .ExecuteDeleteAsync(token);
        await db.KoHUnits.Where(u => u.SessionId == session.Id && u.IsTest)
            .ExecuteDeleteAsync(token);

        await runtime.DeleteCredentialAsync(session.ChallengeId, session.Id, true, token);
        await runtime.DeleteVolumeAsync(session.ChallengeId, session.Id, true, token);

        session.ClosedAt ??= now;
        session.ResourcesDeletedAt = now;
        await db.SaveChangesAsync(token);
    }

    private KoHAdminChallengeModel BuildChallenge(GameChallenge challenge, IReadOnlyList<ReportRow> reports,
        IReadOnlyList<KoHTestSession> sessions, IReadOnlyDictionary<int, string> participantNames,
        HashSet<int> eligible, DateTimeOffset gameEnd, DateTimeOffset now)
    {
        var state = challenge.KoHState;
        var resultType = state?.ResultType ?? KoHResultType.Rank;
        var settlement = state?.Settlement ?? KoHSettlement.RoundSum;
        var high = state?.HighPoints ?? 100m;
        var low = state?.LowPoints ?? 0m;
        var decay = state?.Decay ?? 0.8m;
        var rankLimit = state?.RankLimit;
        var normalize = state?.Normalize ?? false;
        var normalizeTarget = state?.NormalizeTarget ?? 100m;
        var config = new KoHChallengeConfig(resultType, settlement, high, low, decay, rankLimit,
            normalize, normalizeTarget);
        var cutoff = challenge.DeadlineUtc is { } deadline && deadline < gameEnd ? deadline : gameEnd;
        var health = state?.Container is null ? null : engine.GetHealth(state.Id);
        var reporterSync = state is null ? null : notifier.GetReporterSync(state.Id);

        var challengeReports = reports
            .Where(r => r.ChallengeId == challenge.Id && !r.IsTest)
            .OrderByDescending(r => r.AcceptedAt)
            .ToList();

        var effective = challengeReports
            .GroupBy(r => r.UnitId)
            .ToDictionary(g => g.Key, g => g.Max(r => r.Revision));

        var liveFactor = ComputeNormalizationFactor(challengeReports, config, challenge.Id, eligible);

        var units = challengeReports.Take(200).Select(report =>
        {
            var raws = KoHReportReader.Deserialize(report.RawResultsJson);
            var counted = KoHEligibility.Filter(raws, eligible, resultType)
                .ToDictionary(r => r.ParticipationId);

            return new KoHAdminUnitModel
            {
                UnitId = report.UnitId,
                RoundId = report.RoundId,
                Sequence = report.UnitSequence,
                Revision = report.Revision,
                Effective = effective.GetValueOrDefault(report.UnitId) == report.Revision,
                AcceptedAt = report.AcceptedAt,
                Results = raws.Select(raw =>
                {
                    var ignored = !counted.ContainsKey(raw.ParticipationId);
                    return new KoHAdminResultItem
                    {
                        ParticipationId = raw.ParticipationId,
                        TeamName = participantNames.GetValueOrDefault(raw.ParticipationId),
                        Rank = raw.Rank,
                        Score = raw.Score,
                        Ignored = ignored,
                        Points = !ignored && counted.TryGetValue(raw.ParticipationId, out var result)
                            ? ScalePoints(PointsFor(result, resultType, high, low, decay, rankLimit), liveFactor,
                                normalize)
                            : 0m
                    };
                }).ToList()
            };
        }).ToList();

        var session = sessions.FirstOrDefault(s => s.ChallengeId == challenge.Id);

        var testReports = session is null
            ? []
            : reports
                .Where(r => r.ChallengeId == challenge.Id && r.IsTest && r.SessionId == session.Id)
                .OrderByDescending(r => r.AcceptedAt)
                .ToList();

        var testEffective = testReports
            .GroupBy(r => r.UnitId)
            .ToDictionary(g => g.Key, g => g.Max(r => r.Revision));

        var testConfig = new KoHChallengeConfig(
            session?.ResultType ?? resultType,
            session?.Settlement ?? settlement,
            high, low, decay, rankLimit, normalize, normalizeTarget);
        var testFactor = ComputeNormalizationFactor(testReports, testConfig, challenge.Id,
            session?.Teams.Select(team => team.SyntheticParticipationId).ToHashSet());

        var testUnits = testReports.Take(200).Select(report => new KoHAdminUnitModel
        {
            UnitId = report.UnitId,
            RoundId = report.RoundId,
            Sequence = report.UnitSequence,
            Revision = report.Revision,
            Effective = testEffective.GetValueOrDefault(report.UnitId) == report.Revision,
            AcceptedAt = report.AcceptedAt,
            Results = KoHReportReader.Deserialize(report.RawResultsJson).Select(raw => new KoHAdminResultItem
            {
                ParticipationId = raw.ParticipationId,
                TeamName = session?.Teams
                    .FirstOrDefault(t => t.SyntheticParticipationId == raw.ParticipationId)?.TeamName,
                Rank = raw.Rank,
                Score = raw.Score,
                Points = ScalePoints(PointsFor(raw, report.ResultType, high, low, decay, rankLimit), testFactor,
                    normalize)
            }).ToList()
        }).ToList();

        return new()
        {
            ChallengeId = challenge.Id,
            Title = challenge.Title,
            IsEnabled = challenge.IsEnabled,
            ResultType = resultType,
            Settlement = settlement,
            HighPoints = high,
            LowPoints = low,
            Decay = decay,
            RankLimit = rankLimit,
            Normalize = normalize,
            NormalizeTarget = normalizeTarget,
            ConfigVersion = state?.ConfigVersion ?? 1,
            ReporterUpdatedAt = state?.ReporterUpdatedAt,
            EligibleCount = eligible.Count,
            EligibilityVersion = KoHEligibility.ComputeVersion(eligible),
            EventSubscribers = state is null ? 0 : notifier.GetSubscriberCount(state.Id),
            ReporterEligibilityVersion = reporterSync?.Version,
            ReporterEligibilityAt = reporterSync?.ReportedAt,
            CanRestart = challenge.IsEnabled && now < cutoff,
            CanReset = !challenge.IsEnabled || gameEnd < now,
            ResourcesDeletedAt = state?.ResourcesDeletedAt,
            ContainerEntry = state?.Container?.Entry,
            ContainerRunning = state?.Container is not null,
            HealthStatus = health?.Status ?? KoHHealthStatus.Unknown,
            HealthCheckedAt = health?.CheckedAt,
            LastReportAt = challengeReports.Count == 0 ? null : challengeReports.Max(r => r.AcceptedAt),
            ReportCount = challengeReports.Count,
            TestSession = session is null ? null : BuildTestSessionModel(session),
            TestLastReportAt = testReports.Count == 0 ? null : testReports.Max(r => r.AcceptedAt),
            TestReportCount = testReports.Count,
            Units = units,
            TestUnits = testUnits
        };
    }

    private KoHTestSessionModel BuildTestSessionModel(KoHTestSession session) =>
        new()
        {
            SessionId = session.Id,
            CreatedAt = session.CreatedAt,
            ExpiresAt = session.ExpiresAt,
            ContainerEntry = session.Container?.Entry,
            Teams = session.Teams.Select(team => new KoHTestTeamModel
            {
                ParticipationId = team.SyntheticParticipationId,
                TeamName = team.TeamName,
                Token = TestTeamProtector.Unprotect(team.ProtectedToken)
            }).ToList()
        };

    private async Task DestroyLiveContainerAsync(KoHGameState state, CancellationToken token)
    {
        if (state.Container is not { } container)
            return;

        try
        {
            await containerManager.DestroyContainerAsync(container, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "KoH: failed to destroy container {Container}", container.ContainerId);
        }

        db.Containers.Remove(container);
        state.Container = null;
        state.ContainerId = null;
        state.SpecHash = null;
    }

    private static decimal ComputeNormalizationFactor(IReadOnlyList<ReportRow> reports,
        KoHChallengeConfig config, int challengeId, IReadOnlySet<int>? allowed = null)
    {
        if (!config.Normalize || reports.Count == 0)
            return 1m;

        var snapshots = reports.Select(r =>
        {
            var results = KoHReportReader.Deserialize(r.RawResultsJson);
            if (allowed is not null)
                results = results.Where(x => allowed.Contains(x.ParticipationId)).ToList();

            return new KoHReportSnapshot(r.UnitId, r.UnitSequence, r.Revision, r.AcceptedAt, results);
        }).ToList();

        return KoHStandings.GetNormalizationFactor(new KoHChallengeHistory(challengeId, config, snapshots));
    }

    private static decimal ScalePoints(decimal points, decimal factor, bool normalize) =>
        normalize
            ? KoHScoring.RoundNormalized(points * factor)
            : KoHScoring.Normalize(points * factor);

    private static decimal PointsFor(KoHRawResult result, KoHResultType resultType, decimal high, decimal low,
        decimal decay, int? rankLimit)
    {
        if (resultType == KoHResultType.Score)
            return result.Score is decimal score ? KoHScoring.Normalize(score) : 0m;

        return result.Rank is > 0
            ? KoHScoring.CalculateRankPoints(result.Rank.Value, high, low, decay, rankLimit)
            : 0m;
    }

    private static string ComputeSpecHash(GameChallenge challenge, KoHResultType resultType,
        KoHSettlement settlement)
    {
        var raw = string.Join('|',
            challenge.ContainerImage,
            challenge.ExposePort ?? 80,
            challenge.CPUCount ?? 1,
            challenge.MemoryLimit ?? 128,
            challenge.StorageLimit ?? 256,
            challenge.NetworkMode ?? NetworkMode.Open,
            resultType,
            settlement);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private async Task InvalidateCachesAsync(int gameId, CancellationToken token)
    {
        try
        {
            await cacheHelper.RemoveAsync(CacheKey.KoHScoreboard(gameId), token);
            await cacheHelper.RemoveAsync(CacheKey.KoHTimeline(gameId), token);
            await cacheHelper.RemoveAsync(CacheKey.TotalScoreboard(gameId), token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "KoH game was reset but scoreboard cache invalidation failed");
        }
    }

    private static string HashToken(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private sealed record ReportRow(
        int ChallengeId,
        bool IsTest,
        Guid SessionId,
        long UnitId,
        int UnitSequence,
        string RoundId,
        int Revision,
        KoHResultType ResultType,
        KoHSettlement Settlement,
        DateTimeOffset AcceptedAt,
        string RawResultsJson);
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using GZCTF.Models.Data;
using GZCTF.Models.Internal;
using GZCTF.Services.Container.Manager;
using GZCTF.Utils;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace GZCTF.Services.KoH;

/// <summary>
/// Owns live KoH Game containers: creates, reconciles and cleans them up.
/// Reports are push-based; this service never scores or advances rounds.
/// </summary>
public sealed class KoHEngine(
    IServiceScopeFactory scopeFactory,
    IOptions<KoHGameConfig> gameOptions,
    ILogger<KoHEngine> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan HealthInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<Guid, KoHHealthSnapshot> _health = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastHealthCheck = new();

    public KoHHealthSnapshot? GetHealth(Guid stateOrSessionId) => _health.GetValueOrDefault(stateOrSessionId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunPassAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogErrorMessage(e, "KoH engine pass failed, will retry");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunPassAsync(CancellationToken token)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var manager = scope.ServiceProvider.GetRequiredService<IContainerManager>();
        var runtime = scope.ServiceProvider.GetRequiredService<IKoHGameRuntime>();
        var gameService = scope.ServiceProvider.GetRequiredService<IKoHGameService>();
        var now = DateTimeOffset.UtcNow;

        await CleanupTestSessionsAsync(db, manager, runtime, now, token);

        // Include games whose KoH challenges are all disabled: the engine must still
        // see them to stop the last running container.
        var gameIds = await db.Games.AsNoTracking()
            .Where(g => g.StartTimeUtc <= now && now <= g.EndTimeUtc &&
                        g.Challenges.Any(c => c.Type == ChallengeType.KingOfTheHill))
            .Select(g => g.Id)
            .ToListAsync(token);

        foreach (var gameId in gameIds)
        {
            try
            {
                await ProcessGameAsync(db, manager, runtime, gameService, gameId, now, token);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogErrorMessage(e, $"KoH engine failed for game {gameId}");
            }
        }

        await CleanupEndedStatesAsync(db, manager, now, token);
    }

    private async Task ProcessGameAsync(AppDbContext db, IContainerManager manager, IKoHGameRuntime runtime,
        IKoHGameService gameService, int gameId, DateTimeOffset now, CancellationToken token)
    {
        var gameEnd = await db.Games.AsNoTracking()
            .Where(g => g.Id == gameId)
            .Select(g => g.EndTimeUtc)
            .SingleAsync(token);

        var challenges = await db.GameChallenges.AsNoTracking().IgnoreAutoIncludes()
            .Where(c => c.GameId == gameId && c.Type == ChallengeType.KingOfTheHill)
            .ToListAsync(token);

        foreach (var challenge in challenges)
        {
            // The scoring window ends at the earlier of the game end and the
            // challenge deadline. At that point the container is stopped but the
            // volume and reporter credential are kept, so extending the deadline
            // resumes the same game instead of starting over.
            var cutoff = challenge.DeadlineUtc is { } deadline && deadline < gameEnd
                ? deadline
                : gameEnd;

            if (!challenge.IsEnabled || now >= cutoff)
            {
                await StopChallengeContainerAsync(db, manager, challenge.Id, token);
                continue;
            }

            if (string.IsNullOrWhiteSpace(challenge.ContainerImage))
            {
                logger.SystemLog($"KoH challenge {challenge.Id} has no container image, skipping launch",
                    TaskStatus.Failed, LogLevel.Warning);
                continue;
            }

            var ensured = await gameService.EnsureStateAsync(challenge.Id, token);
            var state = await db.KoHGameStates
                .Include(s => s.Container)
                .SingleAsync(s => s.Id == ensured.Id, token);

            var specHash = ComputeSpecHash(challenge, state);
            var running = state.ReporterRevokedAt is null &&
                          state.Container is { ContainerId.Length: > 0 } container &&
                          await runtime.IsRunningAsync(container.ContainerId, token);

            if (state.Container is not null && running && state.SpecHash == specHash)
            {
                await ProbeHealthAsync(state, token);
                continue;
            }

            if (state.Container is not null)
                await DestroyLiveContainerAsync(db, manager, state, token);

            await CreateLiveContainerAsync(db, manager, runtime, gameService, challenge, state, gameEnd,
                specHash, token);
        }
    }

    private async Task StopChallengeContainerAsync(AppDbContext db, IContainerManager manager,
        int challengeId, CancellationToken token)
    {
        var state = await db.KoHGameStates
            .Include(s => s.Container)
            .FirstOrDefaultAsync(s => s.ChallengeId == challengeId, token);

        if (state?.Container is not null)
            await DestroyLiveContainerAsync(db, manager, state, token);
    }

    private async Task CreateLiveContainerAsync(AppDbContext db, IContainerManager manager,
        IKoHGameRuntime runtime, IKoHGameService gameService, GameChallenge challenge, KoHGameState state,
        DateTimeOffset gameEnd, string specHash, CancellationToken token)
    {
        // Credentials are bound to container instances: every (re)creation gets a new
        // reporter token, so a rebuilt container can never keep reporting with an old one.
        var reporterToken = await gameService.RotateReporterTokenAsync(state, token);
        var resources = await runtime.PrepareAsync(challenge.Id, state.Id, false, reporterToken,
            challenge.StorageLimit ?? 256, token);

        var environment = new Dictionary<string, string>
        {
            ["GZCTF_KOH_API_BASE"] = gameOptions.Value.ApiBase.TrimEnd('/'),
            ["GZCTF_KOH_RESULT_TYPE"] = state.ResultType.ToString().ToLowerInvariant(),
            ["GZCTF_KOH_SETTLEMENT"] = state.Settlement.ToString(),
            ["GZCTF_KOH_DATA_DIR"] = resources.MountPath
        };

        var secretEnvironment = new List<ContainerSecretEnvironment>();
        if (resources.SecretName is null)
            environment["GZCTF_KOH_REPORTER_TOKEN"] = reporterToken;
        else
            secretEnvironment.Add(new("GZCTF_KOH_REPORTER_TOKEN", resources.SecretName,
                KoHRunnerConstants.GameReporterSecretKey));

        Models.Data.Container? container = null;

        try
        {
            container = await manager.CreateContainerAsync(new()
            {
                Name = KoHRunnerConstants.GameContainerName(challenge.Id),
                Image = challenge.ContainerImage!,
                TeamId = $"koh-game-{challenge.Id}",
                UserId = Guid.Empty,
                ChallengeId = challenge.Id,
                GameId = challenge.GameId,
                ExposedPort = challenge.ExposePort ?? 80,
                CPUCount = challenge.CPUCount ?? 1,
                MemoryLimit = challenge.MemoryLimit ?? 128,
                StorageLimit = challenge.StorageLimit ?? 256,
                NetworkMode = resources.NetworkMode,
                EnableTrafficCapture = false,
                Role = KoHRunnerConstants.GameRole,
                UseClusterFirstDns = true,
                EnvironmentVariables = environment,
                SecretEnvironmentVariables = secretEnvironment,
                PersistentVolume = new(resources.VolumeName, resources.MountPath)
            }, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogErrorMessage(e, $"Failed to launch KoH Game challenge {challenge.Id}");
        }

        if (container is null)
            return;

        container.ExpectStopAt = gameEnd;

        try
        {
            db.Containers.Add(container);
            state.Container = container;
            state.ContainerId = container.Id;
            state.SpecHash = specHash;
            state.ResourcesCleanupAfter = null;
            state.ResourcesDeletedAt = null;
            await db.SaveChangesAsync(token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogErrorMessage(e, $"Failed to record KoH Game challenge {challenge.Id}, destroying it");
            await manager.DestroyContainerAsync(container, CancellationToken.None);
            throw;
        }

        logger.SystemLog($"KoH Game launched for challenge {challenge.Id}: {container.Entry}",
            TaskStatus.Success, LogLevel.Information);
    }

    private async Task DestroyLiveContainerAsync(AppDbContext db, IContainerManager manager,
        KoHGameState state, CancellationToken token)
    {
        if (state.Container is not { } container)
            return;

        try
        {
            await manager.DestroyContainerAsync(container, token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "KoH: failed to destroy container {Container}", container.ContainerId);
        }

        db.Containers.Remove(container);
        state.Container = null;
        state.ContainerId = null;
        state.SpecHash = null;
        _health.TryRemove(state.Id, out _);
        _lastHealthCheck.TryRemove(state.Id, out _);
        await db.SaveChangesAsync(token);
    }

    private async Task CleanupEndedStatesAsync(AppDbContext db, IContainerManager manager,
        DateTimeOffset now, CancellationToken token)
    {
        // Game end only stops the container. The volume and reporter credential are
        // kept until an administrator explicitly cleans up resources from the UI.
        var states = await db.KoHGameStates
            .Include(s => s.Container)
            .Include(s => s.Challenge)
            .ThenInclude(c => c.Game)
            .Where(s => s.Challenge.Game.EndTimeUtc < now && s.ContainerId != null)
            .ToListAsync(token);

        foreach (var state in states)
            await DestroyLiveContainerAsync(db, manager, state, token);
    }

    private async Task CleanupTestSessionsAsync(AppDbContext db, IContainerManager manager,
        IKoHGameRuntime runtime, DateTimeOffset now, CancellationToken token)
    {
        var sessions = await db.KoHTestSessions
            .Include(s => s.Container)
            .Where(s => s.ResourcesDeletedAt == null && (s.ClosedAt != null || s.ExpiresAt <= now))
            .ToListAsync(token);

        foreach (var session in sessions)
        {
            if (session.Container is { } container)
            {
                try
                {
                    await manager.DestroyContainerAsync(container, token);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogDebug(e, "KoH: failed to destroy test container {Container}",
                        container.ContainerId);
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
    }

    private async Task ProbeHealthAsync(KoHGameState state, CancellationToken token)
    {
        if (state.Container is not { } container)
            return;

        var now = DateTimeOffset.UtcNow;
        var last = _lastHealthCheck.GetValueOrDefault(state.Id, DateTimeOffset.MinValue);
        if (now - last < HealthInterval)
            return;

        _lastHealthCheck[state.Id] = now;
        var healthy = await KoHNetwork.ProbeTcpAsync(container.IP, container.Port, HealthTimeout, token);
        _health[state.Id] = new(healthy ? KoHHealthStatus.Healthy : KoHHealthStatus.Unhealthy, now);
    }

    private static string ComputeSpecHash(GameChallenge challenge, KoHGameState state)
    {
        var raw = string.Join('|',
            challenge.ContainerImage,
            challenge.ExposePort ?? 80,
            challenge.CPUCount ?? 1,
            challenge.MemoryLimit ?? 128,
            challenge.StorageLimit ?? 256,
            challenge.NetworkMode ?? NetworkMode.Open,
            state.ResultType,
            state.Settlement);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }
}

public sealed record KoHHealthSnapshot(KoHHealthStatus Status, DateTimeOffset CheckedAt);

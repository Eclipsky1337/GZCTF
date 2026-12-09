using System.Collections.Concurrent;
using GZCTF.Services.Cache;

namespace GZCTF.Services.KoH;

/// <summary>
/// Last eligibility version a backend reported it is working from.
/// </summary>
public sealed record KoHReporterSync(string Version, DateTimeOffset ReportedAt);

/// <summary>
/// In-process change signal for KoH eligibility, plus the live view of which
/// backends are listening. Every place that changes who may take part in a game
/// (participation status, division, division permissions) calls
/// <see cref="NotifyChangedAsync" />; event streams push a new list and proxied
/// connections re-check their team.
/// <para>
/// The signal is only a wake-up: listeners always recompute from the database and
/// also wake on a timer, so a missed or duplicated signal is harmless. The platform
/// runs as a single instance; with several instances a missed cross-instance signal
/// is caught by the timer.
/// </para>
/// </summary>
public sealed class KoHEligibilityNotifier(CacheHelper cacheHelper, ILogger<KoHEligibilityNotifier> logger)
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource> _signals = new();
    private readonly ConcurrentDictionary<Guid, int> _subscribers = new();
    private readonly ConcurrentDictionary<Guid, KoHReporterSync> _reporterVersions = new();

    /// <summary>
    /// Invalidates the KoH boards of a game and wakes every listener of it.
    /// </summary>
    public async Task NotifyChangedAsync(int gameId)
    {
        try
        {
            await cacheHelper.RemoveAsync(CacheKey.KoHScoreboard(gameId), CancellationToken.None);
            await cacheHelper.RemoveAsync(CacheKey.KoHTimeline(gameId), CancellationToken.None);
            await cacheHelper.RemoveAsync(CacheKey.TotalScoreboard(gameId), CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "KoH eligibility changed but scoreboard cache invalidation failed");
        }

        if (_signals.TryRemove(gameId, out var signal))
            signal.TrySetResult();
    }

    /// <summary>
    /// A task that completes on the next change of the game. Take it before reading
    /// the current state, so a change made while reading is not missed.
    /// </summary>
    public Task NextChange(int gameId) =>
        _signals.GetOrAdd(gameId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    /// <summary>
    /// Waits for <paramref name="change" />, the timeout or cancellation, whichever comes first.
    /// Never throws.
    /// </summary>
    public static Task WaitAsync(Task change, TimeSpan timeout, CancellationToken token) =>
        Task.WhenAny(change, Task.Delay(timeout, token));

    /// <summary>
    /// Registers an open event stream of a reporter session for the admin view.
    /// </summary>
    public IDisposable Subscribe(Guid sessionId)
    {
        _subscribers.AddOrUpdate(sessionId, 1, (_, count) => count + 1);
        return new Subscription(this, sessionId);
    }

    public int GetSubscriberCount(Guid sessionId) => _subscribers.GetValueOrDefault(sessionId);

    public void RecordReporterVersion(Guid sessionId, string version) =>
        _reporterVersions[sessionId] = new(version, DateTimeOffset.UtcNow);

    public KoHReporterSync? GetReporterSync(Guid sessionId) => _reporterVersions.GetValueOrDefault(sessionId);

    private void Unsubscribe(Guid sessionId)
    {
        while (_subscribers.TryGetValue(sessionId, out var count))
        {
            if (count <= 1)
            {
                if (_subscribers.TryRemove(new KeyValuePair<Guid, int>(sessionId, count)))
                    return;
            }
            else if (_subscribers.TryUpdate(sessionId, count - 1, count))
            {
                return;
            }
        }
    }

    private sealed class Subscription(KoHEligibilityNotifier owner, Guid sessionId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Unsubscribe(sessionId);
        }
    }
}

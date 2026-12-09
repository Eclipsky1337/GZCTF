namespace GZCTF.Services.KoH;

/// <summary>
/// Concurrent connection limits for proxied KoH containers. Every team shares one
/// container, so the limit is per team instead of per container: a team that
/// opens many connections only exhausts its own share.
/// </summary>
public sealed class KoHProxyConnectionTracker
{
    public const int PerTeamLimit = 8;
    public const int PerContainerLimit = 512;

    private readonly Lock _lock = new();
    private readonly Dictionary<(Guid Container, int Participation), int> _teams = new();
    private readonly Dictionary<Guid, int> _containers = new();

    /// <summary>
    /// Reserves one connection slot, or returns null when a limit is reached.
    /// Dispose the lease when the connection closes.
    /// </summary>
    public IDisposable? TryAcquire(Guid containerId, int participationId)
    {
        lock (_lock)
        {
            var key = (containerId, participationId);
            var team = _teams.GetValueOrDefault(key);
            var container = _containers.GetValueOrDefault(containerId);

            if (team >= PerTeamLimit || container >= PerContainerLimit)
                return null;

            _teams[key] = team + 1;
            _containers[containerId] = container + 1;
        }

        return new Lease(this, containerId, participationId);
    }

    public int Count(Guid containerId, int participationId)
    {
        lock (_lock)
            return _teams.GetValueOrDefault((containerId, participationId));
    }

    private void Release(Guid containerId, int participationId)
    {
        lock (_lock)
        {
            var key = (containerId, participationId);
            if (_teams.TryGetValue(key, out var team))
            {
                if (team <= 1)
                    _teams.Remove(key);
                else
                    _teams[key] = team - 1;
            }

            if (_containers.TryGetValue(containerId, out var container))
            {
                if (container <= 1)
                    _containers.Remove(containerId);
                else
                    _containers[containerId] = container - 1;
            }
        }
    }

    private sealed class Lease(KoHProxyConnectionTracker owner, Guid containerId, int participationId)
        : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Release(containerId, participationId);
        }
    }
}

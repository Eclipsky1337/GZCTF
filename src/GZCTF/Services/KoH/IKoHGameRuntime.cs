using System.Net.Sockets;

namespace GZCTF.Services.KoH;

public sealed record KoHGameResources(string? SecretName, string VolumeName, string MountPath,
    NetworkMode NetworkMode);

/// <summary>
/// Provider-specific resources needed by a KoH Game container.
/// </summary>
public interface IKoHGameRuntime
{
    Task<KoHGameResources> PrepareAsync(int challengeId, Guid sessionId, bool isTest,
        string reporterToken, int storageLimit, CancellationToken token = default);

    Task DeleteCredentialAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default);

    Task DeleteVolumeAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default);

    Task<bool> IsRunningAsync(string containerId, CancellationToken token = default);
}

public static class KoHNetwork
{
    public static async Task<bool> ProbeTcpAsync(string host, int port, TimeSpan timeout,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0)
            return false;

        using var client = new TcpClient();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await client.ConnectAsync(host, port, timeoutSource.Token);
            return client.Connected;
        }
        catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
        {
            return false;
        }
    }
}

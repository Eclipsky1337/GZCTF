using System.Net;
using Docker.DotNet;
using GZCTF.Services.Container.Provider;

namespace GZCTF.Services.KoH;

public sealed class DockerKoHGameRuntime(
    IContainerProvider<DockerClient, DockerMetadata> provider,
    ILogger<DockerKoHGameRuntime> logger) : IKoHGameRuntime
{
    public Task<KoHGameResources> PrepareAsync(int challengeId, Guid sessionId, bool isTest,
        string reporterToken, int storageLimit, CancellationToken token = default) =>
        Task.FromResult(new KoHGameResources(
            null,
            isTest
                ? KoHRunnerConstants.TestVolumeName(sessionId)
                : KoHRunnerConstants.GameVolumeName(challengeId),
            KoHRunnerConstants.GameDataPath,
            NetworkMode.Open));

    public Task DeleteCredentialAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default) =>
        Task.CompletedTask;

    public async Task DeleteVolumeAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default)
    {
        var name = isTest
            ? KoHRunnerConstants.TestVolumeName(sessionId)
            : KoHRunnerConstants.GameVolumeName(challengeId);

        try
        {
            await provider.GetProvider().Volumes.RemoveAsync(name, false, token);
        }
        catch (DockerApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
    }

    public async Task<bool> IsRunningAsync(string containerId, CancellationToken token = default)
    {
        try
        {
            var info = await provider.GetProvider().Containers.InspectContainerAsync(containerId, token);
            return info.State?.Running == true;
        }
        catch (DockerContainerNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "KoH: failed to inspect container {Container}", containerId);
            return true;
        }
    }
}

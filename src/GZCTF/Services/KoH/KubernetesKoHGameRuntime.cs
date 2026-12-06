using System.Net;
using GZCTF.Models.Internal;
using GZCTF.Services.Container.Provider;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;

namespace GZCTF.Services.KoH;

public sealed class KubernetesKoHGameRuntime(
    IContainerProvider<Kubernetes, KubernetesMetadata> provider,
    IOptions<KoHGameConfig> options,
    ILogger<KubernetesKoHGameRuntime> logger) : IKoHGameRuntime
{
    private const string NetworkPolicyName = "gzctf-network-koh-game";

    private Kubernetes Client => provider.GetProvider();

    private string Namespace => provider.GetMetadata().Config.Namespace;

    public async Task<KoHGameResources> PrepareAsync(int challengeId, Guid sessionId, bool isTest,
        string reporterToken, int storageLimit, CancellationToken token = default)
    {
        var secretName = isTest
            ? KoHRunnerConstants.TestSecretName(sessionId)
            : KoHRunnerConstants.GameSecretName(challengeId);
        var volumeName = isTest
            ? KoHRunnerConstants.TestVolumeName(sessionId)
            : KoHRunnerConstants.GameVolumeName(challengeId);

        await EnsureSecretAsync(secretName, reporterToken, token);
        await EnsureVolumeAsync(volumeName, storageLimit, token);
        await EnsureNetworkPolicyAsync(token);

        return new(secretName, volumeName, KoHRunnerConstants.GameDataPath, NetworkMode.Isolated);
    }

    public async Task DeleteCredentialAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default)
    {
        var name = isTest
            ? KoHRunnerConstants.TestSecretName(sessionId)
            : KoHRunnerConstants.GameSecretName(challengeId);

        try
        {
            await Client.CoreV1.DeleteNamespacedSecretAsync(name, Namespace, cancellationToken: token);
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
    }

    public async Task DeleteVolumeAsync(int challengeId, Guid sessionId, bool isTest,
        CancellationToken token = default)
    {
        var name = isTest
            ? KoHRunnerConstants.TestVolumeName(sessionId)
            : KoHRunnerConstants.GameVolumeName(challengeId);

        try
        {
            await Client.CoreV1.DeleteNamespacedPersistentVolumeClaimAsync(name, Namespace,
                cancellationToken: token);
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
    }

    public async Task<bool> IsRunningAsync(string containerId, CancellationToken token = default)
    {
        try
        {
            var pod = await Client.CoreV1.ReadNamespacedPodAsync(containerId, Namespace,
                cancellationToken: token);

            return pod.Status?.Phase is not ("Failed" or "Succeeded") &&
                   pod.Metadata?.DeletionTimestamp is null;
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogDebug(e, "KoH: failed to inspect pod {Pod}", containerId);
            return true;
        }
    }

    private async Task EnsureSecretAsync(string name, string reporterToken, CancellationToken token)
    {
        var secret = new V1Secret
        {
            Metadata = new() { Name = name, NamespaceProperty = Namespace },
            Type = "Opaque",
            StringData = new Dictionary<string, string>
            {
                [KoHRunnerConstants.GameReporterSecretKey] = reporterToken
            }
        };

        try
        {
            var current = await Client.CoreV1.ReadNamespacedSecretAsync(name, Namespace,
                cancellationToken: token);
            current.StringData = secret.StringData;
            current.Data = null;
            await Client.CoreV1.ReplaceNamespacedSecretAsync(current, name, Namespace,
                cancellationToken: token);
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            await Client.CoreV1.CreateNamespacedSecretAsync(secret, Namespace, cancellationToken: token);
        }
    }

    private async Task EnsureVolumeAsync(string name, int storageLimit, CancellationToken token)
    {
        try
        {
            await Client.CoreV1.ReadNamespacedPersistentVolumeClaimAsync(name, Namespace,
                cancellationToken: token);
            return;
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            // Create below.
        }

        var claim = new V1PersistentVolumeClaim
        {
            Metadata = new() { Name = name, NamespaceProperty = Namespace },
            Spec = new()
            {
                AccessModes = ["ReadWriteOnce"],
                StorageClassName = options.Value.StorageClassName,
                Resources = new()
                {
                    Requests = new Dictionary<string, ResourceQuantity>
                    {
                        ["storage"] = new($"{Math.Max(1, storageLimit)}Mi")
                    }
                }
            }
        };

        await Client.CoreV1.CreateNamespacedPersistentVolumeClaimAsync(claim, Namespace,
            cancellationToken: token);
    }

    private async Task EnsureNetworkPolicyAsync(CancellationToken token)
    {
        var policy = BuildNetworkPolicy();

        try
        {
            await Client.NetworkingV1.ReadNamespacedNetworkPolicyAsync(NetworkPolicyName, Namespace,
                cancellationToken: token);
            await Client.NetworkingV1.ReplaceNamespacedNetworkPolicyAsync(policy, NetworkPolicyName,
                Namespace, cancellationToken: token);
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            await Client.NetworkingV1.CreateNamespacedNetworkPolicyAsync(policy, Namespace,
                cancellationToken: token);
        }
    }

    private V1NetworkPolicy BuildNetworkPolicy() =>
        new()
        {
            Metadata = new() { Name = NetworkPolicyName, NamespaceProperty = Namespace },
            Spec = new()
            {
                PodSelector = new()
                {
                    MatchExpressions =
                    [
                        new V1LabelSelectorRequirement
                        {
                            Key = KoHRunnerConstants.RoleLabel,
                            OperatorProperty = "In",
                            Values = [KoHRunnerConstants.GameRole, KoHRunnerConstants.TestRole]
                        }
                    ]
                },
                PolicyTypes = ["Ingress", "Egress"],
                Ingress =
                [
                    new V1NetworkPolicyIngressRule
                    {
                        FromProperty =
                        [
                            new V1NetworkPolicyPeer
                            {
                                NamespaceSelector = new()
                                {
                                    MatchLabels = new Dictionary<string, string>
                                    {
                                        ["kubernetes.io/metadata.name"] = options.Value.PlatformNamespace
                                    }
                                }
                            }
                        ]
                    }
                ],
                Egress =
                [
                    new V1NetworkPolicyEgressRule
                    {
                        To =
                        [
                            new V1NetworkPolicyPeer
                            {
                                NamespaceSelector = new()
                                {
                                    MatchLabels = new Dictionary<string, string>
                                    {
                                        ["kubernetes.io/metadata.name"] = "kube-system"
                                    }
                                },
                                PodSelector = new()
                                {
                                    MatchLabels = new Dictionary<string, string>
                                    {
                                        ["k8s-app"] = "kube-dns"
                                    }
                                }
                            }
                        ],
                        Ports =
                        [
                            new V1NetworkPolicyPort { Protocol = "UDP", Port = 53 },
                            new V1NetworkPolicyPort { Protocol = "TCP", Port = 53 }
                        ]
                    },
                    new V1NetworkPolicyEgressRule
                    {
                        To =
                        [
                            new V1NetworkPolicyPeer
                            {
                                NamespaceSelector = new()
                                {
                                    MatchLabels = new Dictionary<string, string>
                                    {
                                        ["kubernetes.io/metadata.name"] = options.Value.PlatformNamespace
                                    }
                                }
                            }
                        ],
                        Ports = [new V1NetworkPolicyPort { Protocol = "TCP", Port = 8080 }]
                    }
                ]
            }
        };
}

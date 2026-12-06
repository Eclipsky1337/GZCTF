// SPDX-License-Identifier: LicenseRef-GZCTF-Restricted
// Copyright (C) 2022-2025 GZTimeWalker
// Restricted Component - NOT under AGPLv3.
// See licenses/LicenseRef-GZCTF-Restricted.txt

using System.Net;
using GZCTF.Models.Internal;
using GZCTF.Services.Container.Provider;
using GZCTF.Services.KoH;
using k8s;
using k8s.Autorest;
using k8s.Models;

namespace GZCTF.Services.Container.Manager;

public class KubernetesManager : IContainerManager
{
    private const int MaxCreateAttempts = 3;
    private static readonly TimeSpan CreateRetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly Kubernetes _client;
    private readonly ILogger<KubernetesManager> _logger;
    private readonly KubernetesMetadata _meta;

    public KubernetesManager(IContainerProvider<Kubernetes, KubernetesMetadata> provider,
        ILogger<KubernetesManager> logger)
    {
        _logger = logger;
        _meta = provider.GetMetadata();
        _client = provider.GetProvider();

        logger.SystemLog(StaticLocalizer[nameof(Resources.Program.ContainerManager_K8sMode)],
            TaskStatus.Success,
            LogLevel.Debug);
    }

    public async Task<Models.Data.Container?> CreateContainerAsync(ContainerConfig config,
        CancellationToken token = default)
    {
        var imageName = config.Image.Split("/").LastOrDefault()?.Split(":").FirstOrDefault();

        if (string.IsNullOrWhiteSpace(imageName))
        {
            _logger.SystemLog(
                StaticLocalizer[nameof(Resources.Program.ContainerManager_UnresolvedImageName), config.Image],
                TaskStatus.Failed, LogLevel.Warning);
            return null;
        }

        var authSecretName = _meta.AuthSecretNames.GetForImage(config.Image);
        var options = _meta.Config;

        var chalImage = imageName.ToValidRFC1123String("chal");

        var name = string.IsNullOrWhiteSpace(config.Name)
            ? $"{chalImage}-{Guid.NewGuid().ToString("N")[..16]}"
            : config.Name;

        // GZCTF_FLAG is Per-team dynamic flag issued & audited by the platform.
        //
        // Compliance & Abuse Notice:
        //
        // These env vars are integral to anti-abuse, audit trails and license compliance under
        // the Restricted License (LicenseRef-GZCTF-Restricted). Unauthorized removal, renaming
        // or semantic alteration can indicate an attempt to bypass license terms or weaken
        // challenge isolation guarantees. Downstream extensions MUST preserve their semantics.
        // Modification without a valid authorization may be treated as misuse.
        //
        // References: NOTICE, LICENSE_ADDENDUM.txt, licenses/LicenseRef-GZCTF-Restricted.txt
        var envs = BuildContainerEnv(config);

        var pod = new V1Pod
        {
            Metadata = new V1ObjectMeta
            {
                Name = name,
                NamespaceProperty = options.Namespace,
                Labels = new Dictionary<string, string>
                {
                    ["gzctf.gzti.me/ResourceId"] = name,
                    ["gzctf.gzti.me/Image"] = chalImage,
                    ["gzctf.gzti.me/TeamId"] = config.TeamId,
                    ["gzctf.gzti.me/UserId"] = config.UserId.ToString(),
                    ["gzctf.gzti.me/ChallengeId"] = config.ChallengeId.ToString(),
                    ["gzctf.gzti.me/NetworkMode"] = config.NetworkMode.ToString().ToLowerInvariant()
                }
            },
            Spec = new V1PodSpec
            {
                ImagePullSecrets =
                    authSecretName is null
                        ? Array.Empty<V1LocalObjectReference>()
                        : new List<V1LocalObjectReference> { new() { Name = authSecretName } },
                DnsPolicy = config.UseClusterFirstDns ? "ClusterFirst" : "None",
                DnsConfig = config.UseClusterFirstDns
                    ? null
                    : new() { Nameservers = options.Dns ?? ["223.5.5.5", "114.114.114.114"] },
                EnableServiceLinks = false,
                NodeName = string.IsNullOrWhiteSpace(options.NodeName) ? null : options.NodeName,
                Volumes = config.PersistentVolume is null
                    ? null
                    :
                    [
                        new V1Volume
                        {
                            Name = "persistent-data",
                            PersistentVolumeClaim = new() { ClaimName = config.PersistentVolume.Name }
                        }
                    ],
                Containers =
                [
                    new V1Container
                    {
                        Name = name,
                        Image = config.Image,
                        ImagePullPolicy = "Always",
                        Env = envs,
                        VolumeMounts = config.PersistentVolume is null
                            ? null
                            :
                            [
                                new V1VolumeMount
                                {
                                    Name = "persistent-data",
                                    MountPath = config.PersistentVolume.MountPath
                                }
                            ],
                        Ports = [new V1ContainerPort { ContainerPort = config.ExposedPort }],
                        Resources = new V1ResourceRequirements
                        {
                            Limits = new Dictionary<string, ResourceQuantity>
                            {
                                ["cpu"] = new($"{config.CPUCount * 100}m"),
                                ["memory"] = new($"{config.MemoryLimit}Mi"),
                                ["ephemeral-storage"] = new($"{config.StorageLimit}Mi")
                            },
                            Requests = new Dictionary<string, ResourceQuantity>
                            {
                                ["cpu"] = new("10m"), ["memory"] = new("32Mi")
                            }
                        }
                    }
                ],
                RestartPolicy = "Never",
                AutomountServiceAccountToken = false
            }
        };

        if (config.Role is not null)
            pod.Metadata.Labels[KoHRunnerConstants.RoleLabel] = config.Role;

        pod = await CreatePodWithRetryAsync(pod, options.Namespace, token);

        if (pod is null)
        {
            _logger.SystemLog(
                StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerInstanceCreationFailed),
                    config.Image.Split("/").LastOrDefault() ?? ""], TaskStatus.Failed,
                LogLevel.Warning);
            return null;
        }

        // Service is needed for port mapping
        var service = new V1Service
        {
            ApiVersion = "v1",
            Kind = "Service",
            Metadata = new V1ObjectMeta
            {
                Name = name,
                NamespaceProperty = _meta.Config.Namespace,
                Labels = new Dictionary<string, string> { ["gzctf.gzti.me/ResourceId"] = name }
            },
            Spec = new V1ServiceSpec
            {
                Type = _meta.ExposePort ? "NodePort" : "ClusterIP",
                Ports = [new V1ServicePort { Port = config.ExposedPort, TargetPort = config.ExposedPort }],
                Selector = new Dictionary<string, string> { ["gzctf.gzti.me/ResourceId"] = name }
            }
        };

        var createdService = await CreateServiceWithRetryAsync(service, _meta.Config.Namespace, token);
        if (createdService is null)
        {
            // Remove the pod if service creation failed; the retry helper already logged.
            await TryDeletePodAsync(name, _meta.Config.Namespace, token, force: true);
            return null;
        }

        service = createdService;

        var container = new Models.Data.Container
        {
            ContainerId = name,
            Image = config.Image,
            Port = config.ExposedPort,
            IP = service.Spec.ClusterIP,
            IsProxy = !_meta.ExposePort,
            // No tracking for k8s-managed containers
            Status = ContainerStatus.Running
        };

        if (!_meta.ExposePort)
            return container;

        container.PublicIP = _meta.PublicEntry;
        container.PublicPort = service.Spec.Ports[0].NodePort;

        return container;
    }

    public async Task DestroyContainerAsync(Models.Data.Container container, CancellationToken token = default)
    {
        // Delete both resources independently: a failed Service deletion must not
        // skip the Pod deletion (a leftover Pod with a deterministic name would
        // otherwise block every subsequent creation).
        await TryDeleteServiceAsync(container.ContainerId, _meta.Config.Namespace, token);
        await TryDeletePodAsync(container.ContainerId, _meta.Config.Namespace, token, force: false);

        container.Status = ContainerStatus.Destroyed;
    }

    private async Task<V1Pod?> CreatePodWithRetryAsync(V1Pod pod, string ns, CancellationToken token)
    {
        var name = pod.Metadata.Name;

        for (var attempt = 1; attempt <= MaxCreateAttempts; attempt++)
        {
            try
            {
                return await _client.CoreV1.CreateNamespacedPodAsync(pod, ns, cancellationToken: token);
            }
            catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.Conflict)
            {
                // A deterministic name (KoH containers) can collide with a stale Pod.
                _logger.SystemLog(
                    StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerExisted), name],
                    TaskStatus.Duplicate, LogLevel.Warning);

                await DeletePodAndServiceAsync(name, ns, token);

                if (attempt < MaxCreateAttempts)
                    await Task.Delay(CreateRetryDelay, token);
            }
            catch (HttpOperationException e)
            {
                _logger.LogCreationFailedWithHttpContext(name,
                    e.Response?.StatusCode ?? HttpStatusCode.BadRequest,
                    e.Response?.Content ?? string.Empty);
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.LogErrorMessage(e,
                    StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerCreationFailed), name]);
                return null;
            }
        }

        _logger.SystemLog(
            StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerCreationFailed), name],
            TaskStatus.Failed, LogLevel.Warning);
        return null;
    }

    private async Task<V1Service?> CreateServiceWithRetryAsync(V1Service service, string ns, CancellationToken token)
    {
        var name = service.Metadata.Name;

        for (var attempt = 1; attempt <= MaxCreateAttempts; attempt++)
        {
            try
            {
                return await _client.CoreV1.CreateNamespacedServiceAsync(service, ns, cancellationToken: token);
            }
            catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.Conflict)
            {
                _logger.SystemLog(
                    StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerExisted), name],
                    TaskStatus.Duplicate, LogLevel.Warning);

                await TryDeleteServiceAsync(name, ns, token);

                if (attempt < MaxCreateAttempts)
                    await Task.Delay(CreateRetryDelay, token);
            }
            catch (HttpOperationException e)
            {
                _logger.LogServiceCreationFailedWithHttpContext(name,
                    e.Response?.StatusCode ?? HttpStatusCode.BadRequest,
                    e.Response?.Content ?? string.Empty);
                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception e)
            {
                _logger.LogErrorMessage(e,
                    StaticLocalizer[nameof(Resources.Program.ContainerManager_ServiceCreationFailed), name]);
                return null;
            }
        }

        _logger.SystemLog(
            StaticLocalizer[nameof(Resources.Program.ContainerManager_ServiceCreationFailed), name],
            TaskStatus.Failed, LogLevel.Warning);
        return null;
    }

    private async Task DeletePodAndServiceAsync(string name, string ns, CancellationToken token)
    {
        await TryDeleteServiceAsync(name, ns, token);
        await TryDeletePodAsync(name, ns, token, force: true);
    }

    private async Task<bool> TryDeletePodAsync(string name, string ns, CancellationToken token, bool force)
    {
        try
        {
            await _client.CoreV1.DeleteNamespacedPodAsync(name, ns,
                gracePeriodSeconds: force ? 0 : (int?)null, cancellationToken: token);
            return true;
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            _logger.LogErrorMessage(e,
                StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerDeletionFailed), name]);
            return false;
        }
    }

    private async Task<bool> TryDeleteServiceAsync(string name, string ns, CancellationToken token)
    {
        try
        {
            await _client.CoreV1.DeleteNamespacedServiceAsync(name, ns, cancellationToken: token);
            return true;
        }
        catch (HttpOperationException e) when (e.Response?.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            _logger.LogErrorMessage(e,
                StaticLocalizer[nameof(Resources.Program.ContainerManager_ContainerDeletionFailed), name]);
            return false;
        }
    }

    private static IList<V1EnvVar> BuildContainerEnv(ContainerConfig config)
    {
        var envs = new List<V1EnvVar>(5)
        {
            new() { Name = "GZCTF_TEAM_ID", Value = config.TeamId },
            new() { Name = "GZCTF_USER_ID", Value = config.UserId.ToString() },
            new() { Name = "GZCTF_CHALLENGE_ID", Value = config.ChallengeId.ToString() }
        };

        if (config.GameId is int gameId)
            envs.Add(new V1EnvVar { Name = "GZCTF_GAME_ID", Value = gameId.ToString() });

        if (!string.IsNullOrWhiteSpace(config.Flag))
            envs.Add(new V1EnvVar { Name = "GZCTF_FLAG", Value = config.Flag });

        foreach (var (name, value) in config.EnvironmentVariables)
            envs.Add(new() { Name = name, Value = value });

        foreach (var secret in config.SecretEnvironmentVariables)
            envs.Add(new()
            {
                Name = secret.Name,
                ValueFrom = new()
                {
                    SecretKeyRef = new() { Name = secret.SecretName, Key = secret.SecretKey }
                }
            });

        return envs;
    }
}

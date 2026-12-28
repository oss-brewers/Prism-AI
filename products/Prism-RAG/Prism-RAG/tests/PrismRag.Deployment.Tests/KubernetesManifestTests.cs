using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The Kubernetes assets of the Scale profile (WP-9.7; NFR-PORT-004, 005, 008) as written: the settings and variables are
/// keys the hosts read, the Prism-RAG containers run hardened and probed, each deployment waits for the migration and has a
/// disruption budget, the ingestion workers scale on the depth of their queue, secrets are references only, the namespace
/// refuses traffic no policy allows, and the images are the release's. <c>./build.ps1 deploy-assets</c> renders the
/// overlays and validates them against the API's schemas; <c>KubernetesAssetsTests</c> applies them to a cluster.
/// </summary>
public sealed partial class KubernetesManifestTests
{
    private static readonly string[] _workloadKinds = ["Deployment", "Job"];

    private static IEnumerable<ManifestDocument> PrismRagWorkloads =>
        KubernetesManifests.Resources.Where(document => _workloadKinds.Contains(document.Kind) && KubernetesManifests.Containers(document).Any(container => IsPrismRag(container.Container)));

    [Fact]
    public void Every_setting_and_variable_of_a_Prism_RAG_container__is_a_key_the_hosts_read()
    {
        var settings = KubernetesManifests.All
            .Where(document => document.Kind == "ConfigMap" && document.Name!.StartsWith("prismrag-", StringComparison.Ordinal))
            .SelectMany(document => ((Dictionary<object, object?>?)Node.Path(document.Content, "data") ?? []).Keys.Select(key => $"{document.File}: {key}"));
        // The workloads' own variables and those an overlay's patch adds to them (a patch's container names no image).
        var variables = KubernetesManifests.All.Where(document => _workloadKinds.Contains(document.Kind))
            .SelectMany(workload => KubernetesManifests.Containers(workload).Where(container => IsPrismRag(container.Container) || Node.Text(container.Container, "image") is null)
                .SelectMany(container => Node.List(container.Container, "env").Select(variable => $"{workload.File}: {Node.Text(variable, "name")}")));

        var unknown = settings.Concat(variables)
            .Where(entry => !DeploymentKeys.IsKnown(entry[(entry.IndexOf(": ", StringComparison.Ordinal) + 2)..]))
            .ToArray();

        unknown.Should().BeEmpty("every setting of a Prism-RAG container must be a key a host reads (the options catalogue, or Prism Gateway's options)");
    }

    [Fact]
    public void Prism_RAG_pods__run_as_non_root_with_a_read_only_root__no_capabilities__no_token__and_bounded_memory()
    {
        var weak = new List<string>();
        foreach (var workload in PrismRagWorkloads)
        {
            var pod = Node.Path(workload.Content, "spec", "template", "spec");
            if (Node.Text(pod, "securityContext", "runAsNonRoot") != "true" || Node.Text(pod, "securityContext", "seccompProfile", "type") != "RuntimeDefault")
            {
                weak.Add($"{workload.Name}: the pod is not non-root with the runtime's seccomp profile");
            }

            if (Node.Text(pod, "automountServiceAccountToken") != "false")
            {
                weak.Add($"{workload.Name}: the pod mounts a service account token");
            }
        }

        // The containers of the workloads and those a component adds to them.
        foreach (var workload in PrismRagWorkloads.Concat(KubernetesManifests.All.Where(document => document.File.StartsWith("components/", StringComparison.Ordinal) && _workloadKinds.Contains(document.Kind))))
        {
            foreach (var (_, container) in KubernetesManifests.Containers(workload))
            {
                var name = $"{workload.Name}/{Node.Text(container, "name")}";
                if (Node.Text(container, "securityContext", "allowPrivilegeEscalation") != "false"
                    || Node.Text(container, "securityContext", "readOnlyRootFilesystem") != "true"
                    || !Node.List(container, "securityContext", "capabilities", "drop").Contains("ALL"))
                {
                    weak.Add($"{name}: not hardened");
                }

                if (Node.Text(container, "resources", "requests", "memory") is null || Node.Text(container, "resources", "limits", "memory") is null)
                {
                    weak.Add($"{name}: no memory request and limit");
                }
            }
        }

        weak.Should().BeEmpty("Prism-RAG containers run as non-root with a read-only root filesystem (NFR-PORT-008)");
    }

    [Fact]
    public void Every_Prism_RAG_deployment__is_probed__waits_for_the_migration__and_has_a_disruption_budget()
    {
        var budgets = KubernetesManifests.In("base").Where(document => document.Kind == "PodDisruptionBudget")
            .Select(document => Node.Text(document.Content, "spec", "selector", "matchLabels", "app.kubernetes.io/name"))
            .ToHashSet();
        var problems = new List<string>();
        foreach (var deployment in PrismRagWorkloads.Where(workload => workload.Kind == "Deployment" && workload.File.StartsWith("base/", StringComparison.Ordinal)))
        {
            var containers = KubernetesManifests.Containers(deployment).ToArray();
            if (containers.Where(container => container.Kind == "containers").Any(container => Node.Path(container.Container, "readinessProbe") is null || Node.Path(container.Container, "livenessProbe") is null))
            {
                problems.Add($"{deployment.Name}: a container without readiness and liveness probes");
            }

            if (!containers.Any(container => container.Kind == "initContainers" && Image(container.Container) == DeploymentImages.Qualified(DeploymentImages.Migrator) && Node.List(container.Container, "args").Contains("--wait")))
            {
                problems.Add($"{deployment.Name}: does not wait for the migration (an init container running the migrator with --wait)");
            }

            if (!budgets.Contains(Node.Text(deployment.Content, "spec", "selector", "matchLabels", "app.kubernetes.io/name")))
            {
                problems.Add($"{deployment.Name}: no pod disruption budget");
            }

            if (Node.Text(deployment.Content, "spec", "strategy", "rollingUpdate", "maxUnavailable") != "0")
            {
                problems.Add($"{deployment.Name}: a rolling update may take a replica away before its successor is ready");
            }
        }

        var migrator = KubernetesManifests.In("base").Single(document => document.Kind == "Job");
        problems.Should().BeEmpty();
        KubernetesManifests.Containers(migrator).Select(container => Image(container.Container)).Should().Equal(DeploymentImages.Qualified(DeploymentImages.Migrator));
    }

    [Fact]
    public void The_ingestion_workers_scale_on_the_depth_of_their_queue__and_the_API_on_its_processor()
    {
        var scaler = KubernetesManifests.In("base").Single(document => document.Kind == "ScaledObject");
        var trigger = Node.List(scaler.Content, "spec", "triggers").Single();
        var api = KubernetesManifests.In("base").Single(document => document.Kind == "HorizontalPodAutoscaler");

        Node.Text(scaler.Content, "spec", "scaleTargetRef", "name").Should().Be("prismrag-worker-ingestion");
        Node.Text(trigger, "type").Should().Be("postgresql");
        Node.Text(trigger, "metadata", "query").Should().MatchRegex(@"FROM jobs WHERE queue = 'ingestion'");
        Node.Text(trigger, "authenticationRef", "name").Should().NotBeNull();
        Node.Text(api.Content, "spec", "scaleTargetRef", "name").Should().Be("prismrag-api");

        // The scaling rules of L11, section 7, kept: the ingestion workers at 20 ready jobs each, 1 to 8 replicas; the API at
        // 70 % processor, 2 to 10 replicas.
        Node.Text(scaler.Content, "spec", "minReplicaCount").Should().Be("1");
        Node.Text(scaler.Content, "spec", "maxReplicaCount").Should().Be("8");
        Node.Text(trigger, "metadata", "targetQueryValue").Should().Be("20");
        Node.Text(api.Content, "spec", "minReplicas").Should().Be("2");
        Node.Text(api.Content, "spec", "maxReplicas").Should().Be("10");
        Node.List(api.Content, "spec", "metrics").Select(metric => Node.Text(metric, "resource", "target", "averageUtilization")).Should().Contain("70");
    }

    [Fact]
    public void The_base__runs_the_API_on_prism_rag__the_workers_on_prism_rag_parser__and_no_executor()
    {
        // L11, section 7 (C7.3): API, ingress, migrator, network policy, settings, an ingestion worker and a background
        // worker; the sandbox executor left with the agents.
        var images = KubernetesManifests.In("base").Where(document => document.Kind == "Deployment")
            .ToDictionary(document => document.Name!, document => KubernetesManifests.Containers(document).Where(container => container.Kind == "containers").Select(container => Image(container.Container)).ToArray());
        var names = KubernetesManifests.All.Select(document => document.Name ?? string.Empty).Concat(KubernetesManifests.All.Select(document => document.File));

        images.Keys.Should().BeEquivalentTo(["prismrag-api", "prismrag-worker-ingestion", "prismrag-worker-background"]);
        images["prismrag-api"].Should().Equal(DeploymentImages.Qualified(DeploymentImages.Api));
        images["prismrag-worker-ingestion"].Should().Equal(DeploymentImages.Qualified(DeploymentImages.Parser));
        images["prismrag-worker-background"].Should().Equal(DeploymentImages.Qualified(DeploymentImages.Parser));
        names.Should().NotContain(name => name.Contains("executor", StringComparison.OrdinalIgnoreCase) || name.Contains("sandbox", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Each_role_group__is_given_its_roles()
    {
        string? Roles(string deployment) => KubernetesManifests.Containers(KubernetesManifests.In("base").Single(document => document.Kind == "Deployment" && document.Name == deployment))
            .Where(container => container.Kind == "containers")
            .SelectMany(container => Node.List(container.Container, "env"))
            .Where(variable => Node.Text(variable, "name") == "Prism__Rag__Host__Roles")
            .Select(variable => Node.Text(variable, "value"))
            .SingleOrDefault();

        Roles("prismrag-api").Should().Be("api");
        Roles("prismrag-worker-ingestion").Should().Be("ingestion");
        Roles("prismrag-worker-background").Should().Be("compilation,sync,scheduler");
    }

    [Theory]
    [InlineData("overlays/local")]
    [InlineData("overlays/scale")]
    public void Each_overlay_names_the_database_by_a_host_that_resolves_from_the_autoscalers_namespace(string overlay)
    {
        // KEDA's operator connects with this host from its own namespace, where a bare service name does not resolve (D-R1-43).
        var database = KubernetesManifests.In(overlay).Single(document => document.Kind == "ConfigMap" && document.Name == "prismrag-database");

        Node.Text(database.Content, "data", "Prism__Rag__Database__Host").Should().Contain(".", "a bare service name resolves only inside its own namespace");
    }

    [Fact]
    public void Secrets_are_references__never_values_in_the_manifests()
    {
        var secrets = KubernetesManifests.All.Where(document => document.Kind == "Secret").Select(document => document.File).ToArray();
        var settings = KubernetesManifests.All
            .Where(document => document.Kind == "ConfigMap")
            .SelectMany(document => ((Dictionary<object, object?>?)Node.Path(document.Content, "data") ?? []).Select(pair => (document.File, Key: pair.Key.ToString()!)))
            .Where(setting => CredentialName().IsMatch(setting.Key.Split("__")[^1]))
            .Select(setting => $"{setting.File}: {setting.Key}")
            .ToArray();
        var values = KubernetesManifests.All.Where(document => _workloadKinds.Contains(document.Kind))
            .SelectMany(workload => KubernetesManifests.Containers(workload).SelectMany(container => Node.List(container.Container, "env")))
            .Where(variable => CredentialName().IsMatch(Node.Text(variable, "name")!.Split("__")[^1]) && Node.Path(variable, "value") is not null)
            .Select(variable => Node.Text(variable, "name"))
            .ToArray();

        secrets.Should().BeEmpty("the secret prismrag-secrets is made by the operator, never shipped");
        settings.Should().BeEmpty("a credential is read from a file of the secret, through a …File setting");
        values.Should().BeEmpty("a credential is never a value in a manifest");
    }

    [Fact]
    public void Every_Prism_RAG_host__is_given_the_key_encryption_key__which_both_key_rings_need()
    {
        // Production refuses to start a host whose key rings (the secret store's and the hosts' own, D-R1-01) would be stored
        // unencrypted, so every API and worker container reads the key's file from the secret prismrag-secrets.
        var settings = KubernetesManifests.In("base")
            .Where(document => document.Kind == "ConfigMap" && ((Dictionary<object, object?>?)Node.Path(document.Content, "data"))?.GetValueOrDefault("Prism__Rag__Security__KeyEncryptionKeyFile") as string == "/run/secrets/key_encryption_key")
            .Select(document => document.Name)
            .ToHashSet();
        var problems = new List<string>();
        foreach (var deployment in PrismRagWorkloads.Where(workload => workload.Kind == "Deployment" && workload.File.StartsWith("base/", StringComparison.Ordinal)))
        {
            var secretVolumes = Node.List(deployment.Content, "spec", "template", "spec", "volumes")
                .Where(volume => Node.Text(volume, "secret", "secretName") == "prismrag-secrets")
                .Select(volume => Node.Text(volume, "name"))
                .ToHashSet();
            foreach (var (_, container) in KubernetesManifests.Containers(deployment).Where(container => container.Kind == "containers" && IsPrismRag(container.Container)))
            {
                if (!Node.List(container, "envFrom").Any(source => settings.Contains(Node.Text(source, "configMapRef", "name"))))
                {
                    problems.Add($"{deployment.Name}: not given Prism__Rag__Security__KeyEncryptionKeyFile");
                }

                if (!Node.List(container, "volumeMounts").Any(mount => secretVolumes.Contains(Node.Text(mount, "name")) && Node.Text(mount, "mountPath") == "/run/secrets"))
                {
                    problems.Add($"{deployment.Name}: does not mount prismrag-secrets at /run/secrets");
                }
            }
        }

        settings.Should().NotBeEmpty();
        problems.Should().BeEmpty();
    }

    [Fact]
    public void Nothing_reaches_a_pod_of_the_namespace__unless_a_policy_lets_it()
    {
        var deny = KubernetesManifests.In("base").Where(document => document.Kind == "NetworkPolicy")
            .Where(policy => Node.Path(policy.Content, "spec", "podSelector") is Dictionary<object, object?> { Count: 0 } && Node.Path(policy.Content, "spec", "ingress") is null)
            .ToArray();

        deny.Should().ContainSingle("a policy selecting every pod with no ingress rule refuses what no other policy allows");
        Node.List(deny[0].Content, "spec", "policyTypes").Should().Contain("Ingress");
    }

    [Fact]
    public void Prism_RAG_images_take_the_release_version__and_third_party_images_are_pinned()
    {
        var version = Regex.Match(File.ReadAllText(Path.Combine(Repository.SolutionRoot, "Directory.Build.props")), "<VersionPrefix>([^<]+)</VersionPrefix>").Groups[1].Value;
        var tags = KubernetesManifests.All.Where(document => document.File.EndsWith("kustomization.yaml", StringComparison.Ordinal))
            .SelectMany(document => Node.List(document.Content, "images").Select(image => (document.File, Name: Node.Text(image, "name"), Tag: Node.Text(image, "newTag"))))
            .ToArray();
        var untagged = KubernetesManifests.All.Where(document => _workloadKinds.Contains(document.Kind))
            .SelectMany(workload => KubernetesManifests.Containers(workload).Select(container => Node.Text(container.Container, "image")).OfType<string>())
            .Where(image => DeploymentImages.IsPrismRag(image) ? image != DeploymentImages.Qualified(DeploymentImages.NameOf(image)!) : !Regex.IsMatch(image, @":[^:/@]*\d[^:/@]*$") || image.EndsWith(":latest", StringComparison.Ordinal))
            .ToArray();

        tags.Should().NotBeEmpty().And.OnlyContain(tag => DeploymentImages.IsPrismRag(tag.Name) && tag.Name == DeploymentImages.Qualified(DeploymentImages.NameOf(tag.Name!)!) && tag.Tag == version, $"every Prism-RAG image is the release's ({version}), set in the kustomization");
        untagged.Should().BeEmpty("a Prism-RAG image takes its tag from the kustomization, and a third-party image is pinned by a version tag");
    }

    [Fact]
    public void Every_manifest_file__is_named_by_its_kustomization()
    {
        var orphans = new List<string>();
        foreach (var kustomization in KubernetesManifests.All.Where(document => document.File.EndsWith("kustomization.yaml", StringComparison.Ordinal)))
        {
            var folder = Path.GetDirectoryName(kustomization.File)!.Replace('\\', '/');
            var named = Node.List(kustomization.Content, "resources").Select(entry => entry!.ToString()!)
                .Concat(Node.List(kustomization.Content, "patches").Select(patch => Node.Text(patch, "path")).OfType<string>())
                .ToHashSet(StringComparer.Ordinal);
            orphans.AddRange(Directory.EnumerateFiles(Path.Combine(KubernetesManifests.Root, folder), "*.yaml")
                .Select(Path.GetFileName)
                .Where(file => file != "kustomization.yaml" && !named.Contains(file!))
                .Select(file => $"{folder}/{file}"));
        }

        orphans.Should().BeEmpty("a manifest no kustomization names is never applied");
    }

    private static bool IsPrismRag(Dictionary<object, object?> container) => DeploymentImages.IsPrismRag(Image(container));

    private static string Image(Dictionary<object, object?> container) => Node.Text(container, "image") ?? string.Empty;

    [GeneratedRegex(@"(PASSWORD|SECRET|TOKEN|APIKEY|API_KEY|PRIVATE_KEY|ENCRYPTION_KEY|CREDENTIAL)(?!_?ID$)(?!.*(FILE|File|_ID|Id)$)", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialName();
}

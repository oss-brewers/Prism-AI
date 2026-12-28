using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace PrismRag.E2E.Tests;

/// <summary>
/// A Kubernetes cluster in Docker (kind, pinned in <c>build/tools.json</c>, with its kubeconfig in a file of its own) with
/// KEDA, the release's images loaded into it, and the overlay <c>deploy/kubernetes/overlays/local</c> applied: PostgreSQL
/// and an object store in the namespace, the API on a node port published on this machine. The cluster is deleted
/// afterwards. A machine where kind cannot run skips the tests with the reason.
/// </summary>
public sealed class KubernetesClusterFixture : IAsyncLifetime
{
    // The images of the base and the projects they are built from (C7.3: the workers run the worker host's image).
    private static readonly (string Image, string Project)[] _images =
    [
        ("prism-rag", "src/Hosts/PrismRag.Api/PrismRag.Api.csproj"),
        ("prism-rag-parser", "src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj"),
        ("prism-rag-migrator", "src/Hosts/PrismRag.Migrator/PrismRag.Migrator.csproj"),
    ];

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-kind-");

    public string Cluster { get; } = $"prismrag-e2e-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3))}";

    public string Version { get; } = Environment.GetEnvironmentVariable("PRISM_RAG_VERSION") ?? "0.1.0";

    /// <summary>The port of this machine the API's node port is published on.</summary>
    public int Port { get; } = FreePort();

    public Uri Address => new($"http://127.0.0.1:{Port}/");

    /// <summary>Why the cluster could not be made, when it could not; the tests skip with it.</summary>
    public string? Unavailable { get; private set; }

    /// <summary>When the overlay was applied.</summary>
    public DateTimeOffset Applied { get; private set; }

    private string Kubeconfig => Path.Combine(_folder.FullName, "kubeconfig");

    private string Kind { get; set; } = "kind";

    private string Kubectl { get; set; } = "kubectl";

    public async ValueTask InitializeAsync()
    {
        if ((await ComposeFixture.DockerAsync(["version", "--format", "{{.Server.Os}}"])).ExitCode != 0)
        {
            Unavailable = "Docker is not available, and kind runs its cluster in Docker.";
            return;
        }

        Kind = await ToolAsync("Install-PinnedTool -Name kind");
        Kubectl = await ToolAsync("Install-PinnedTool -Name kubectl");
        var keda = await ToolAsync("Save-PinnedManifest -Name keda");
        await EnsureImagesAsync();

        var configuration = Path.Combine(_folder.FullName, "cluster.yaml");
        await File.WriteAllTextAsync(configuration, $"""
            kind: Cluster
            apiVersion: kind.x-k8s.io/v1alpha4
            # Docker Desktop's engine may run on cgroup v1, which the kubelet refuses unless told otherwise.
            kubeadmConfigPatches:
              - |
                kind: KubeletConfiguration
                failCgroupV1: false
            nodes:
              - role: control-plane
                image: {NodeImage()}
                extraPortMappings:
                  - containerPort: 30080
                    hostPort: {Port}
                    listenAddress: 127.0.0.1
            """);
        var created = await RunAsync(Kind, "create", "cluster", "--name", Cluster, "--config", configuration, "--kubeconfig", Kubeconfig, "--wait", "5m");
        if (created.ExitCode != 0)
        {
            Unavailable = $"kind could not make a cluster on this machine: {created.Output}";
            return;
        }

        foreach (var (image, _) in _images)
        {
            var archive = Path.Combine(_folder.FullName, $"{image}.tar");
            await MustAsync(ComposeFixture.DockerAsync(["image", "save", "--output", archive, $"{ComposeFixture.ImagePrefix}/{image}:{Version}"]));
            await MustAsync(RunAsync(Kind, "load", "image-archive", archive, "--name", Cluster));
            File.Delete(archive);
        }

        await MustAsync(KubectlAsync("apply", "--server-side", "-f", keda));
        foreach (var deployment in new[] { "keda-operator", "keda-metrics-apiserver", "keda-admission" })
        {
            await MustAsync(KubectlAsync("-n", "keda", "rollout", "status", $"deployment/{deployment}", "--timeout", "5m"));
        }

        await MustAsync(KubectlAsync("create", "namespace", "prismrag"));
        var secrets = Directory.CreateDirectory(Path.Combine(_folder.FullName, "secrets"));
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "postgres_password"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "key_encryption_key"), Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "bootstrap_token"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)));
        await File.WriteAllTextAsync(Path.Combine(secrets.FullName, "s3_secret_key"), Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)));
        await MustAsync(KubectlAsync("-n", "prismrag", "create", "secret", "generic", "prismrag-secrets", "--from-file", secrets.FullName));

        // The overlay as kustomize renders it, with the images of this run's version (PRISM_RAG_VERSION), which kind holds.
        var rendered = await MustAsync(KubectlAsync("kustomize", Path.Combine(ComposeFixture.SolutionRoot(), "deploy", "kubernetes", "overlays", "local")));
        var manifests = Path.Combine(_folder.FullName, "local.yaml");
        await File.WriteAllTextAsync(manifests, System.Text.RegularExpressions.Regex.Replace(rendered.Output, @"(image: ghcr\.io/oss-brewers/prism-rag[a-z-]*):\S+", $"$1:{Version}"));
        Applied = TimeProvider.System.GetUtcNow();
        await MustAsync(KubectlAsync("apply", "-f", manifests));
        await MustAsync(KubectlAsync("-n", "prismrag", "wait", "--for=condition=complete", "job/prismrag-migrator", "--timeout", "10m"));
        foreach (var deployment in new[] { "prismrag-api", "prismrag-worker-ingestion", "prismrag-worker-background" })
        {
            await MustAsync(KubectlAsync("-n", "prismrag", "rollout", "status", $"deployment/{deployment}", "--timeout", "10m"));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Kind != "kind")
        {
            await RunAsync(Kind, "delete", "cluster", "--name", Cluster, "--kubeconfig", Kubeconfig);
        }

        _folder.Delete(recursive: true);
    }

    /// <summary>Runs kubectl against the cluster.</summary>
    public Task<CommandResult> KubectlAsync(params string[] arguments) => RunAsync(Kubectl, ["--kubeconfig", Kubeconfig, .. arguments]);

    /// <summary>A resource of the namespace as JSON.</summary>
    public async Task<JsonElement> GetAsync(params string[] resource)
    {
        var result = await MustAsync(KubectlAsync(["-n", "prismrag", "get", .. resource, "-o", "json"]));
        return JsonElement.Parse(result.Output).Clone();
    }

    /// <summary>Runs SQL in the namespace's PostgreSQL as the owner.</summary>
    public Task<CommandResult> SqlAsync(string sql) =>
        MustAsync(KubectlAsync("-n", "prismrag", "exec", "deployment/postgres", "--", "psql", "-v", "ON_ERROR_STOP=1", "-U", "prism_rag_owner", "-d", "prismrag", "-tAc", sql));

    private static async Task<CommandResult> MustAsync(Task<CommandResult> command)
    {
        var result = await command;
        result.ExitCode.Should().Be(0, result.Output);
        return result;
    }

    // The path of a tool of build/tools.json, downloaded and checked by the build's own module.
    private static async Task<string> ToolAsync(string call)
    {
        var root = ComposeFixture.SolutionRoot();
        var result = await MustAsync(RunAsync("pwsh", "-NoProfile", "-Command", $"Import-Module '{Path.Combine(root, "build", "lib", "Tools.psm1")}'; {call} -SolutionRoot '{root}'"));
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[^1];
    }

    private static string NodeImage()
    {
        using var pins = JsonDocument.Parse(File.ReadAllText(Path.Combine(ComposeFixture.SolutionRoot(), "build", "tools.json")));
        return pins.RootElement.GetProperty("images").GetProperty("kindNode").GetProperty("image").GetString()!;
    }

    // The images of this version, built from this source when they are missing.
    private async Task EnsureImagesAsync()
    {
        foreach (var (image, project) in _images)
        {
            if ((await ComposeFixture.DockerAsync(["image", "inspect", $"{ComposeFixture.ImagePrefix}/{image}:{Version}"])).ExitCode != 0)
            {
                await MustAsync(RunAsync("dotnet", "publish", project, "-c", "Release", "-t:PublishContainer", "-p:ContainerRuntimeIdentifier=linux-x64", "-p:UseAppHost=false", $"-p:ContainerImageTags={Version}"));
                await MustAsync(ComposeFixture.DockerAsync(["image", "tag", $"{image}:{Version}", $"{ComposeFixture.ImagePrefix}/{image}:{Version}"]));
            }
        }
    }

    private static async Task<CommandResult> RunAsync(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = ComposeFixture.SolutionRoot() };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new CommandResult(process.ExitCode, await output + await error);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>The cluster's tests, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class KubernetesCluster : ICollectionFixture<KubernetesClusterFixture>
{
    public const string Name = "Kubernetes cluster";
}

/// <summary>
/// <c>KubernetesAssetsTests</c> (WP-9.7; NFR-PORT-004, NFR-PORT-005, FR-ADM-011): the manifests apply to a cluster; the
/// migrator's job completes before any deployment becomes ready; the ingestion workers' autoscaler reacts to the depth of
/// their queue; and a rolling update of the API keeps it answering throughout.
/// </summary>
[Trait("Category", "E2E")]
[Collection(KubernetesCluster.Name)]
public sealed class KubernetesAssetsTests(KubernetesClusterFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_manifests_apply__and_every_deployment_becomes_available__with_the_API_on_its_node_port()
    {
        SkipWithoutCluster();
        using var http = Http.Create();

        var deployments = await fixture.GetAsync("deployments");
        using var ready = await http.GetAsync(new Uri(fixture.Address, "health/ready"), Cancellation);

        deployments.GetProperty("items").EnumerateArray()
            .Where(deployment => deployment.GetProperty("metadata").GetProperty("name").GetString()!.StartsWith("prismrag-", StringComparison.Ordinal))
            .Select(deployment => deployment.GetProperty("status").TryGetProperty("availableReplicas", out var available) ? available.GetInt32() : 0)
            .Should().HaveCount(3)
            .And.OnlyContain(available => available >= 1);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task The_migrator_job_completes__before_any_deployment_becomes_ready()
    {
        SkipWithoutCluster();

        var job = await fixture.GetAsync("job/prismrag-migrator");
        var pods = await fixture.GetAsync("pods", "-l", "app.kubernetes.io/part-of=prismrag");
        var completed = job.GetProperty("status").GetProperty("completionTime").GetDateTimeOffset();

        var hosts = pods.GetProperty("items").EnumerateArray().Where(pod => !pod.GetProperty("metadata").GetProperty("name").GetString()!.StartsWith("prismrag-migrator", StringComparison.Ordinal)).ToArray();
        hosts.Should().NotBeEmpty();
        foreach (var pod in hosts)
        {
            var name = pod.GetProperty("metadata").GetProperty("name").GetString();
            var readySince = pod.GetProperty("status").GetProperty("conditions").EnumerateArray()
                .Single(condition => condition.GetProperty("type").GetString() == "Ready").GetProperty("lastTransitionTime").GetDateTimeOffset();
            var wait = pod.GetProperty("status").GetProperty("initContainerStatuses").EnumerateArray()
                .Single(status => status.GetProperty("name").GetString() == "wait-for-schema").GetProperty("state").GetProperty("terminated");

            readySince.Should().BeOnOrAfter(completed, $"{name} becomes ready after the migration");
            wait.GetProperty("exitCode").GetInt32().Should().Be(0, $"{name} waited for the schema");
        }
    }

    [Fact]
    public async Task The_ingestion_workers_autoscaler__reacts_to_the_depth_of_their_queue()
    {
        SkipWithoutCluster();
        const string Owner = "kubernetes-assets-test";

        // Jobs held by a worker that does not exist: they stay in the queue, so its depth stays until they are removed.
        await fixture.SqlAsync($"""
            INSERT INTO jobs (queue, job_id, job_type, payload, status, available_at, max_attempts, lease_token, lease_owner, lease_until, enqueued_at)
            SELECT 'ingestion', 'autoscale-' || n, 'test.autoscale', '{"{}"}'::jsonb, 'leased', now(), 1, gen_random_uuid(), '{Owner}', now() + interval '30 minutes', now()
            FROM generate_series(1, 80) AS n
            """);
        try
        {
            var replicas = 0;
            var deadline = TimeProvider.System.GetUtcNow().AddMinutes(4);
            while (TimeProvider.System.GetUtcNow() < deadline && replicas < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
                replicas = (await fixture.GetAsync("deployment/prismrag-worker-ingestion")).GetProperty("spec").GetProperty("replicas").GetInt32();
            }

            if (replicas < 2)
            {
                // What the autoscaler saw, for the failure's message.
                var scaler = await fixture.KubectlAsync("-n", "prismrag", "get", "scaledobject/prismrag-worker-ingestion", "-o", "jsonpath={.status}");
                var hpa = await fixture.KubectlAsync("-n", "prismrag", "describe", "hpa");
                var operatorLog = await fixture.KubectlAsync("-n", "keda", "logs", "deployment/keda-operator", "--tail", "30");
                replicas.Should().BeGreaterThan(1, $"80 jobs in the ingestion queue ask for more than one worker (one for each 20); the scaler's status: {scaler.Output}; the autoscaler: {hpa.Output}; the operator: {operatorLog.Output}");
            }
        }
        finally
        {
            await fixture.SqlAsync($"DELETE FROM jobs WHERE lease_owner = '{Owner}'");
        }
    }

    [Fact]
    public async Task A_rolling_update_of_the_API__keeps_it_answering_throughout()
    {
        SkipWithoutCluster();
        using var http = Http.Create();
        http.Timeout = TimeSpan.FromSeconds(5);
        using var stop = new CancellationTokenSource();
        var answered = 0;
        var failures = new List<string>();
        var poll = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var response = await http.GetAsync(new Uri(fixture.Address, "health/ready"), CancellationToken.None);
                    if (response.IsSuccessStatusCode)
                    {
                        answered++;
                    }
                    else
                    {
                        failures.Add($"{TimeProvider.System.GetUtcNow():O} {(int)response.StatusCode}");
                    }
                }
                catch (HttpRequestException exception)
                {
                    failures.Add($"{TimeProvider.System.GetUtcNow():O} {exception.Message}");
                }
                catch (TaskCanceledException exception)
                {
                    failures.Add($"{TimeProvider.System.GetUtcNow():O} {exception.Message}");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), CancellationToken.None);
            }
        }, CancellationToken.None);

        var restarted = await fixture.KubectlAsync("-n", "prismrag", "rollout", "restart", "deployment/prismrag-api");
        var rolled = await fixture.KubectlAsync("-n", "prismrag", "rollout", "status", "deployment/prismrag-api", "--timeout", "10m");
        await Task.Delay(TimeSpan.FromSeconds(5), Cancellation);
        await stop.CancelAsync();
        await poll;

        restarted.ExitCode.Should().Be(0, restarted.Output);
        rolled.ExitCode.Should().Be(0, rolled.Output);
        answered.Should().BeGreaterThan(50);
        failures.Should().BeEmpty("a rolling update replaces each replica only once its successor is ready, and a stopping replica leaves the service first");
    }

    private void SkipWithoutCluster() => Assert.SkipWhen(fixture.Unavailable is not null, fixture.Unavailable ?? string.Empty);
}

/// <summary>The tests' own HTTP clients, from a factory as the analysers ask.</summary>
internal static class Http
{
    private static readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

    public static HttpClient Create() => _services.GetRequiredService<IHttpClientFactory>().CreateClient();
}

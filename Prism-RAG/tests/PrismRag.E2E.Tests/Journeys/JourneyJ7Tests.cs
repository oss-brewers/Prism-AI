using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Plugins.Secrets.DataProtection;
using PrismRag.Plugins.Storage.FileSystem;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J7 (product document 04): Omar operates the platform. What a test can show of it runs here, on a deployment of
/// this process: PostgreSQL in a container, the schema applied by the real migrator, and three hosts on that database
/// with the roles and queues the Kubernetes manifests give the API, the ingestion workers and the background workers (run
/// workers among them), sharing the PostgreSQL queue, search store, events and leases, a folder of files and the secret
/// store. The hosts of one process share its id, which a heartbeat carries; each host's heartbeats are told apart by a
/// suffix naming its deployment, and are otherwise written and read as the product does.
/// <list type="number">
/// <item>The scale profile's assets (NFR-PORT-004, NFR-PORT-005): the overlay <c>overlays/scale</c> builds on the base, whose
/// API, ingestion workers and background workers are separate deployments, the ingestion workers scaled by KEDA on the
/// depth of their queue; their roles are roles a worker accepts, and the hosts here run with them. Deploying it to a cluster
/// and the 72-hour soak are exit criterion E3-7, attested; <c>KubernetesAssetsTests</c> applies the local overlay to a
/// kind cluster.</item>
/// <item>The admin console's API shows the hosts with their roles, versions, heartbeats and queues, the queue depths and
/// the dependencies' health (FR-ADM-002). The alert rule on queue age (NFR-OBS-007) reads the gauge the ingestion workers
/// emit; with the ingestion workers stopped and a job's wait moved ten minutes back (ten minutes the test does not wait),
/// the queue's age the status reports is past the rule's threshold, and the stopped worker is shown missing within 30
/// seconds; a worker started again drains the queue.</item>
/// <item>The ingestion concurrency is raised at run time through the runtime settings, and the workers take it without a
/// restart (FR-ADM-003); a workspace's document quota is set, a hard stop refuses new work, and the workspace's usage and
/// quotas are reviewed (FR-ADM-006, FR-ADM-007).</item>
/// <item>The upgrade (FR-ADM-011, NFR-AVAIL-004, NFR-COMP-003): with an agent run suspended for a person's input, the
/// migrator runs while the hosts serve and finds the schema up to date, then every host is replaced by a new one; the
/// suspended run resumes on the new hosts and ends. The upgrade from the previous release's images with requests all the
/// while is <c>UpgradeTests</c> (release tier).</item>
/// <item>A restore drill (FR-ADM-010): a backup of the database and the files, taken with the hosts stopped; data lost;
/// the backup restored, the search index rebuilt with <c>admin search rebuild</c>, and retrieval answers exactly as before.
/// The point-in-time drill with the operators' scripts, from the archived log, is <c>RestoreDrillTests</c> (release
/// tier).</item>
/// </list>
/// </summary>
[Trait("Category", "E2E")]
public sealed partial class JourneyJ7Tests : IAsyncLifetime
{
    private const string Omar = "omar@example.com";

    private static readonly (string File, string Text, string Question)[] _runbook =
    [
        ("restart.txt", "A host that stops answering is restarted by its orchestrator after three failed probes.", "When is a host restarted?"),
        ("backup.txt", "Backups are taken every night at two and kept for thirty days.", "How long are backups kept?"),
        ("pager.txt", "The pager rotates every Monday between the four operators of the team.", "When does the pager rotate?"),
    ];

    private readonly PostgresFixture _server = new();
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("prismrag-j7-");
    private readonly string _secretKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly Dictionary<string, ApiTestHost> _hosts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string?>> _deployments = new(StringComparer.Ordinal);
    private readonly MetricRecorder _metrics = new();
    private string _database = string.Empty;
    private int _generation;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string Files => Path.Combine(_work.FullName, "blobs");

    private ApiTestHost Api => _hosts["prismrag-api"];

    public async ValueTask InitializeAsync() => await _server.InitializeAsync();

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts.Values)
        {
            await host.DisposeAsync();
        }

        await _server.DisposeAsync();
        _metrics.Dispose();
        try
        {
            _work.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The folder is in the temporary directory.
        }
    }

    [Fact]
    public async Task Omar_deploys_watches_tunes_upgrades_and_restores_the_platform()
    {
        // Step 1: the scale profile's assets; the deployment takes its hosts' roles and queues from them.
        ReadScaleProfile();
        _database = await _server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var installed = await MigrateAsync();
        installed.Values.Should().Contain(state => state.StartsWith("applied", StringComparison.Ordinal), "the first run of the migrator installs the schema");
        foreach (var deployment in _deployments.Keys)
        {
            await StartAsync(deployment);
        }

        using var omar = await SignedInAsync(bootstrap: true);
        var team = (await omar.V1.Workspaces.PostAsync(new CreateWorkspaceRequest { Name = "Operations" }, cancellationToken: Cancellation))!.Id!;
        omar.Workspace = team;
        await OkAsync(omar, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        await OkAsync(omar, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        await OkAsync(omar, HttpMethod.Put, "api/v1/default-models/chat", new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" });
        var runbook = (await OkAsync(omar, HttpMethod.Post, "api/v1/datasets", new { name = "Runbook" })).GetProperty("id").GetString()!;
        await UploadAsync(omar, runbook, [.. _runbook.Select(item => (item.File, item.Text))]);
        await IngestedAsync(omar, runbook, _runbook.Length);

        // Step 2: hosts, queues and dependencies in the system status.
        var status = await StatusAsync(omar, state => Hosts(state).Count(host => host.GetProperty("state").GetString() == "running") >= 3);
        foreach (var (deployment, settings) in _deployments)
        {
            var host = Hosts(status).Single(host => host.GetProperty("hostId").GetString()!.EndsWith($":{deployment}-{_generation}", StringComparison.Ordinal));
            // Every host of this process is an API host, which always has the role api; its other roles are the manifest's.
            host.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).Except(["api"]).Should().BeEquivalentTo(Roles(settings).Except(["api"]), $"{deployment} runs the roles of its manifest");
            host.GetProperty("version").GetString().Should().NotBeNullOrWhiteSpace();
            host.GetProperty("queues").EnumerateObject().Select(queue => queue.Name).Should().BeEquivalentTo(Queues(settings).Keys);
        }

        status.GetProperty("queues").EnumerateArray().Should().Contain(queue => queue.GetProperty("queue").GetString() == "ingestion" && queue.GetProperty("ready").GetInt64() == 0 && queue.GetProperty("error").ValueKind == JsonValueKind.Null);
        var dependencies = status.GetProperty("dependencies").EnumerateArray().ToDictionary(dependency => dependency.GetProperty("name").GetString()!, dependency => dependency);
        dependencies.Keys.Should().Contain("database");
        dependencies["database"].GetProperty("state").GetString().Should().Be("healthy");
        dependencies.Values.Select(dependency => dependency.GetProperty("provider").GetString()).Should().Contain(["search.postgres", "queue.postgres", "storage.filesystem", "secrets.dataprotection"]);
        dependencies.Values.Should().OnlyContain(dependency => dependency.GetProperty("state").GetString() != "unhealthy", status.GetProperty("dependencies").ToString());

        // Step 2: the alert on queue age reads the gauge the ingestion workers emit, and its condition holds when jobs wait.
        var (metric, threshold) = QueueAgeAlert();
        var gauge = TelemetryCatalog.Instruments.Single(instrument => instrument.PrometheusName == metric);
        gauge.Name.Should().Be("prismrag.jobs.queue.age");
        await Eventually.BecomesTrueAsync(() => _metrics.Measured(gauge.Name, "queue=ingestion"), "the ingestion workers measure the queue's age", TimeSpan.FromSeconds(30), Cancellation);
        await StopAsync("prismrag-worker-ingestion");
        await UploadAsync(omar, runbook, ("escalation.txt", "Incidents of the first severity are escalated to the duty manager at once."));
        await WaitedAsync("ingestion", TimeSpan.FromMinutes(10));
        status = await StatusAsync(omar, state => Hosts(state).Any(host => host.GetProperty("hostId").GetString()!.Contains("prismrag-worker-ingestion", StringComparison.Ordinal) && host.GetProperty("state").GetString() == "missing"), TimeSpan.FromSeconds(60));
        var waiting = status.GetProperty("queues").EnumerateArray().Single(queue => queue.GetProperty("queue").GetString() == "ingestion");
        waiting.GetProperty("ready").GetInt64().Should().BePositive();
        waiting.GetProperty("oldestReadySeconds").GetDouble().Should().BeGreaterThan(threshold, $"the alert {metric} > {threshold} fires when jobs wait");
        await StartAsync("prismrag-worker-ingestion");
        await IngestedAsync(omar, runbook, _runbook.Length + 1);
        status = await StatusAsync(omar, state => Queue(state, "ingestion").GetProperty("ready").GetInt64() == 0);
        Queue(status, "ingestion").GetProperty("oldestReadySeconds").ValueKind.Should().Be(JsonValueKind.Null, "the queue is drained and the alert clears");

        // Step 3: the ingestion concurrency raised at run time, taken by the running workers.
        var configured = Queues(_deployments["prismrag-worker-ingestion"])["ingestion"];
        (await SendAsync(omar, HttpMethod.Put, "api/v1/admin/settings/jobs.concurrency", new { value = new Dictionary<string, int> { ["ingestion"] = configured + 2 } })).Status.Should().Be(HttpStatusCode.NoContent);
        await StatusAsync(omar, state => IngestionWorker(state).GetProperty("queues").GetProperty("ingestion").GetInt32() == configured + 2, TimeSpan.FromSeconds(60));

        // Step 3: a quota set on the workspace stops new work at its hard limit; usage and quotas reviewed.
        var documents = _runbook.Length + 1;
        var quotas = await OkAsync(omar, HttpMethod.Put, $"api/v1/admin/quotas/{team}/documents", new { softLimit = documents - 1, hardLimit = documents });
        Quota(quotas, "documents").GetProperty("used").GetInt64().Should().Be(documents);
        Quota(quotas, "documents").GetProperty("state").GetString().Should().Be("exceeded");
        using (var refused = new MultipartFormDataContent { { new ByteArrayContent("One document too many."u8.ToArray()), "files", "extra.txt" } })
        using (var answer = await omar.Http.PostAsync(new Uri($"api/v1/datasets/{runbook}/documents", UriKind.Relative), refused, Cancellation))
        {
            var problem = await answer.Content.ReadAsStringAsync(Cancellation);
            ((int)answer.StatusCode).Should().BeInRange(400, 499, problem);
            problem.Should().Contain("quota.exceeded");
        }

        var usage = await OkAsync(omar, HttpMethod.Get, $"api/v1/workspaces/{team}/usage");
        var lines = usage.GetProperty("lines").EnumerateArray().ToList();
        lines.Should().Contain(line => line.GetProperty("feature").GetString() == "ingestion.embed" && line.GetProperty("calls").GetInt64() > 0, "the embedding calls of the ingestion are counted: {0}", usage);
        lines.Where(line => line.GetProperty("feature").GetString() == "knowledge.upload").Sum(line => line.GetProperty("documents").GetInt64()).Should().Be(documents, "every document uploaded is counted, the refused one not");
        Quota(await OkAsync(omar, HttpMethod.Get, $"api/v1/workspaces/{team}/quotas"), "documents").GetProperty("hardLimit").GetInt64().Should().Be(documents);
        await OkAsync(omar, HttpMethod.Put, $"api/v1/admin/quotas/{team}/documents", new { softLimit = (long?)null, hardLimit = (long?)null });

        // Step 4: a run suspended for a person's input; the migrator runs while the hosts serve; every host is replaced.
        var (agent, run) = await SuspendedRunAsync(omar);
        var upgraded = await MigrateAsync();
        upgraded.Values.Should().NotBeEmpty().And.OnlyContain(state => state == "up to date", "the schema is the release's already");
        _generation++;
        foreach (var deployment in _deployments.Keys.ToList())
        {
            var old = _hosts[deployment];
            _hosts.Remove(deployment);
            await StartAsync(deployment);
            await old.DisposeAsync();
        }

        using (var resumed = await SignedInAsync(bootstrap: false))
        {
            resumed.Workspace = team;
            var request = await InputRequestAsync(resumed, agent, run);
            await OkAsync(resumed, HttpMethod.Post, $"api/v1/agents/{agent}/runs/{run}/responses", new { requestId = request, payload = new { change = "Upgrade to the next release" } });
            await Eventually.BecomesTrueAsync(
                async () => (await OkAsync(resumed, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}")).GetProperty("status").GetString() == "succeeded",
                "the suspended run resumes on the new hosts and ends",
                TimeSpan.FromMinutes(2),
                Cancellation);
        }

        // Step 5: the restore drill.
        using var operatorAfter = await SignedInAsync(bootstrap: false);
        operatorAfter.Workspace = team;
        var before = await RetrieveAsync(operatorAfter, runbook);
        before.Should().OnlyContain(ranked => ranked.Count > 0);
        await StopAllAsync();
        var backup = await BackupAsync();
        await StartAllAsync();
        using (var lost = await SignedInAsync(bootstrap: false))
        {
            lost.Workspace = team;
            await OkAsync(lost, HttpMethod.Delete, $"api/v1/datasets/{runbook}");
            (await SendAsync(lost, HttpMethod.Get, $"api/v1/datasets/{runbook}")).Status.Should().Be(HttpStatusCode.NotFound);
        }

        await StopAllAsync();
        await RestoreAsync(backup);
        await StartAllAsync();
        using var restored = await SignedInAsync(bootstrap: false);
        restored.Workspace = team;
        var rebuild = await OkAsync(restored, HttpMethod.Post, "api/v1/admin/search/rebuild", new { datasetIds = Array.Empty<string>() });
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                var operation = await OkAsync(restored, HttpMethod.Get, $"api/v1/operations/{rebuild.GetProperty("operationId").GetString()}");
                operation.GetProperty("status").GetString().Should().NotBe("failed", operation.ToString());
                return operation.GetProperty("status").GetString() == "succeeded";
            },
            "the index is rebuilt from the database and the files",
            TimeSpan.FromMinutes(2),
            Cancellation);
        try
        {
            await IngestedAsync(restored, runbook, _runbook.Length + 1);
        }
        catch (InvalidOperationException stuck)
        {
            var runs = await OkAsync(restored, HttpMethod.Get, $"api/v1/datasets/{runbook}/ingestion-runs");
            var jobs = await _server.ExecuteAsync(new NpgsqlConnectionStringBuilder(_database).Database!, "SELECT queue, job_type, status, available_at, attempt, dedup_key, lease_owner, lease_until, last_error FROM jobs", Cancellation);
            throw new InvalidOperationException($"{stuck.Message}\nRuns: {runs}\nJobs:\n{jobs}", stuck);
        }
        (await RetrieveAsync(restored, runbook)).Should().BeEquivalentTo(before, options => options.WithStrictOrdering(), "retrieval answers exactly as before the loss");
    }

    // The manifests of the scale profile: the overlay builds on the base; the deployments of the API and of the workers,
    // with the roles and the queues their containers are given; and the autoscaler of the ingestion workers.
    private void ReadScaleProfile()
    {
        var root = Path.Combine(ComposeFixture.SolutionRoot(), "deploy", "kubernetes");
        var overlay = Yaml(Path.Combine(root, "overlays", "scale", "kustomization.yaml")).Single();
        ((List<object>)overlay["resources"]!).Should().Contain("../../base");
        var documents = Directory.EnumerateFiles(Path.Combine(root, "base"), "*.yaml").SelectMany(Yaml).ToList();
        var deployments = documents.Where(document => document["kind"] as string == "Deployment").ToList();
        foreach (var deployment in deployments)
        {
            var name = (string)Map(deployment["metadata"])["name"]!;
            var container = Map(((List<object>)Map(Map(Map(deployment["spec"])["template"])["spec"])["containers"]!)[0]);
            var settings = ((List<object>)container["env"]!).Select(Map).Where(variable => variable.ContainsKey("value"))
                .Where(variable => ((string)variable["name"]!).StartsWith("PrismRag__Host__", StringComparison.Ordinal) || ((string)variable["name"]!).StartsWith("PrismRag__Jobs__Queues__", StringComparison.Ordinal))
                .ToDictionary(variable => ((string)variable["name"]!).Replace("__", ":", StringComparison.Ordinal), variable => (string?)variable["value"], StringComparer.Ordinal);
            _deployments[name] = settings;
        }

        _deployments.Keys.Should().BeEquivalentTo(["prismrag-api", "prismrag-worker-ingestion", "prismrag-worker-background"], "the API and two kinds of worker are separate deployments");
        Roles(_deployments["prismrag-api"]).Should().Equal("api");
        Roles(_deployments["prismrag-worker-ingestion"]).Should().Equal("ingestion");
        Roles(_deployments["prismrag-worker-background"]).Should().Contain("runs").And.NotContain("ingestion");
        Queues(_deployments["prismrag-worker-ingestion"]).Keys.Should().Equal("ingestion");
        foreach (var worker in new[] { "prismrag-worker-ingestion", "prismrag-worker-background" })
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(_deployments[worker]).Build();
            HostRoleOptions.FromConfiguration(configuration, HostKind.Worker).RoleNames.Should().BeEquivalentTo(Roles(_deployments[worker]), "a worker accepts the roles of its manifest");
        }

        var scaler = documents.Single(document => document["kind"] as string == "ScaledObject");
        Map(Map(scaler["spec"])["scaleTargetRef"])["name"].Should().Be("prismrag-worker-ingestion");
        ((string)Map(Map(((List<object>)Map(scaler["spec"])["triggers"]!)[0])["metadata"])["query"]!).Should().Contain("queue = 'ingestion'", "the ingestion workers scale on their queue's depth");
    }

    // The alert rule on queue age of the observability assets: the metric it reads and its threshold in seconds.
    private static (string Metric, double Threshold) QueueAgeAlert()
    {
        var file = Yaml(Path.Combine(ComposeFixture.SolutionRoot(), "deploy", "observability", "prometheus", "alerts.yaml")).Single();
        var rule = ((List<object>)Map(((List<object>)file["groups"]!)[0])["rules"]!).Select(Map).Single(rule => rule["alert"] as string == "PrismRagQueueAgeHigh");
        var match = AlertExpression().Match((string)rule["expr"]!);
        match.Success.Should().BeTrue($"the rule compares a metric with a threshold: {rule["expr"]}");
        return (match.Groups["metric"].Value, double.Parse(match.Groups["threshold"].Value, CultureInfo.InvariantCulture));
    }

    // The migrator's report: each module, and whether it applied migrations or was up to date.
    private async Task<Dictionary<string, string>> MigrateAsync()
    {
        var migrator = Path.Combine(ComposeFixture.SolutionRoot(), "src", "Hosts", "PrismRag.Migrator", "bin", Configuration(), "net10.0", "PrismRag.Migrator.dll");
        File.Exists(migrator).Should().BeTrue($"the migrator is built: {migrator}");
        var (exitCode, output) = await DotnetWithEnvironmentAsync(
            ["exec", migrator],
            new Dictionary<string, string>
            {
                ["ConnectionStrings__prismrag"] = _database,
                ["PrismRag__Plugins__SearchIndex__Provider"] = "postgres",
                ["DOTNET_ENVIRONMENT"] = "Production",
            });
        exitCode.Should().Be(0, output);
        return MigratorLine().Matches(output).ToDictionary(match => match.Groups["module"].Value, match => match.Groups["state"].Value, StringComparer.Ordinal);
    }

    private Task StartAllAsync() => Task.WhenAll(_deployments.Keys.Select(StartAsync));

    private async Task StopAllAsync()
    {
        foreach (var deployment in _hosts.Keys.ToList())
        {
            await StopAsync(deployment);
        }
    }

    private async Task StopAsync(string deployment)
    {
        var host = _hosts[deployment];
        _hosts.Remove(deployment);
        await host.DisposeAsync();
    }

    // A host of the deployment, with the roles and queues of its manifest and the settings the three share.
    private async Task StartAsync(string deployment)
    {
        // Each host has connection pools of its own, as a host in a process of its own has; one process's hosts would
        // otherwise share one pool of a hundred connections.
        var suffix = $"{deployment}-{_generation}";
        var database = $"{_database};Application Name=prismrag-{suffix}";
        string[] plugins = ["parsing.text", "chunking.builtin", "analysis.standard", NodesPlugin.PluginId, "queue.postgres", "storage.filesystem", "secrets.dataprotection", PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin.PluginId];
        var settings = new Dictionary<string, string?>(_deployments[deployment], StringComparer.Ordinal)
        {
            ["PrismRag:Plugins:JobQueue:Provider"] = "postgres",
            ["PrismRag:Plugins:JobQueue:Options:ConnectionString"] = database,
            ["PrismRag:Plugins:JobQueue:Options:PollInterval"] = "00:00:00.500",
            ["PrismRag:Plugins:EventBus:Provider"] = "postgres",
            ["PrismRag:Plugins:EventBus:Options:ConnectionString"] = database,
            ["PrismRag:Plugins:Leases:Provider"] = "postgres",
            ["PrismRag:Plugins:Leases:Options:ConnectionString"] = database,
            ["PrismRag:Plugins:BlobStore:Provider"] = "filesystem",
            ["PrismRag:Plugins:Catalogue:storage.filesystem:Root"] = Files,
            ["PrismRag:Plugins:SecretStore:Provider"] = "dataprotection",
            ["PrismRag:Plugins:SecretStore:Options:ConnectionString"] = database,
            ["PrismRag:Plugins:SecretStore:Options:KeyEncryption"] = "Key",
            ["PrismRag:Plugins:SecretStore:Options:Key"] = _secretKey,
            ["PrismRag:Plugins:WorkflowHost:Provider"] = PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin.ProviderKey,
            ["PrismRag:Jobs:StatisticsInterval"] = "00:00:01",
            ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
            ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
        };
        for (var plugin = 0; plugin < plugins.Length; plugin++)
        {
            settings[string.Create(CultureInfo.InvariantCulture, $"PrismRag:Plugins:Load:Enabled:{plugin + 1}")] = plugins[plugin];
        }

        _hosts[deployment] = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Database = database,
                PostgresSearch = true,
                Settings = settings,
                Plugins =
                [
                    .. ScriptedCompletions.Plugins,
                    typeof(ParsingTextPlugin).Assembly,
                    typeof(ChunkingPlugin).Assembly,
                    typeof(NodesPlugin).Assembly,
                    typeof(QueuePostgresPlugin).Assembly,
                    typeof(StorageFileSystemPlugin).Assembly,
                    typeof(SecretsDataProtectionPlugin).Assembly,
                    typeof(PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin).Assembly,
                ],
                Configure = builder =>
                {
                    // The hosts of this process share its id; each deployment's heartbeats carry a suffix of their own.
                    var written = builder.Services.Last(descriptor => descriptor.ServiceType == typeof(IHostHeartbeatWriter));
                    builder.Services.Remove(written);
                    builder.Services.AddSingleton<IHostHeartbeatWriter>(provider => new SuffixedHeartbeats((IHostHeartbeatWriter)ActivatorUtilities.CreateInstance(provider, written.ImplementationType!), suffix));
                },
            },
            Cancellation);
    }

    private async Task<PrismRagClient> SignedInAsync(bool bootstrap)
    {
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Api.Address, Transport = Api.CreateHandler(), MaxRetries = 0 });
        if (bootstrap)
        {
            await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Omar, Password = ApiTestHost.Password, DisplayName = "Omar" }, cancellationToken: Cancellation);
        }

        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Omar, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        return client;
    }

    private static async Task<JsonElement> StatusAsync(PrismRagClient client, Func<JsonElement, bool> until, TimeSpan? timeout = null)
    {
        JsonElement status = default;
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                status = await OkAsync(client, HttpMethod.Get, "api/v1/admin/status");
                return until(status);
            },
            "the system status shows it",
            timeout ?? TimeSpan.FromSeconds(30),
            Cancellation);
        return status;
    }

    private static List<JsonElement> Hosts(JsonElement status) => [.. status.GetProperty("hosts").EnumerateArray()];

    private static JsonElement Queue(JsonElement status, string name) => status.GetProperty("queues").EnumerateArray().Single(queue => queue.GetProperty("queue").GetString() == name);

    private JsonElement IngestionWorker(JsonElement status) =>
        Hosts(status).Single(host => host.GetProperty("hostId").GetString()!.EndsWith($":prismrag-worker-ingestion-{_generation}", StringComparison.Ordinal));

    private static JsonElement Quota(JsonElement quotas, string kind) => quotas.GetProperty("quotas").EnumerateArray().Single(quota => quota.GetProperty("kind").GetString() == kind);

    private static string[] Roles(Dictionary<string, string?> settings) => [.. (settings.GetValueOrDefault("PrismRag:Host:Roles") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static Dictionary<string, int> Queues(Dictionary<string, string?> settings) =>
        settings.Where(setting => setting.Key.StartsWith("PrismRag:Jobs:Queues:", StringComparison.Ordinal) && setting.Key.EndsWith(":Concurrency", StringComparison.Ordinal))
            .ToDictionary(setting => setting.Key.Split(':')[3], setting => int.Parse(setting.Value!, CultureInfo.InvariantCulture), StringComparer.Ordinal);

    // The ready jobs of a queue made to have waited the time given: their enqueue moved back, as if no worker had served it.
    private async Task WaitedAsync(string queue, TimeSpan waited)
    {
        await Eventually.BecomesTrueAsync(
            async () => await CountAsync($"SELECT count(*) FROM jobs WHERE queue = '{queue}' AND status = 'ready'") > 0,
            "a job waits in the queue",
            TimeSpan.FromSeconds(30),
            Cancellation);
        var seconds = ((long)waited.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        await ExecuteAsync($"UPDATE jobs SET enqueued_at = enqueued_at - interval '{seconds} seconds', available_at = available_at - interval '{seconds} seconds' WHERE queue = '{queue}' AND status = 'ready'");
    }

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Cancellation))!;
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_database);
        await connection.OpenAsync(Cancellation);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Cancellation);
    }

    // An agent that asks a person for the change to make before it answers, run until it waits for the answer.
    private static async Task<(string Agent, string Run)> SuspendedRunAsync(PrismRagClient client)
    {
        var agent = (await OkAsync(client, HttpMethod.Post, "api/v1/agents", new { name = "Change request" })).GetProperty("id").GetString()!;
        using var draft = await client.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), Cancellation);
        var canvas = new
        {
            schemaVersion = "1.0",
            kind = "agent",
            variables = new { },
            nodes = new object[]
            {
                new { id = "begin", type = "begin", config = new { mode = "conversational", inputs = Array.Empty<object>() } },
                new { id = "details", type = "await-response", config = new { prompt = "Which change?", schema = new { type = "object", properties = new { change = new { type = "string" } }, required = new[] { "change" } } } },
                new { id = "say", type = "message", config = new { text = "The change is recorded." } },
            },
            edges = new[] { new { from = "begin", to = "details" }, new { from = "details", to = "say" } },
        };
        using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative)) { Content = JsonContent.Create(new { canvas }) };
        save.Headers.IfMatch.Add(draft.Headers.ETag!);
        using (var saved = await client.Http.SendAsync(save, Cancellation))
        {
            saved.IsSuccessStatusCode.Should().BeTrue(await saved.Content.ReadAsStringAsync(Cancellation));
        }

        var started = await OkAsync(client, HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "Record a change.", mode = "test", stream = false });
        started.GetProperty("status").GetString().Should().Be("suspended", started.ToString());
        return (agent, started.GetProperty("id").GetString()!);
    }

    // The id of the input the suspended run waits for, from its events.
    private static async Task<string> InputRequestAsync(PrismRagClient client, string agent, string run)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"api/v1/agents/{agent}/runs/{run}/events", UriKind.Relative));
        using var response = await client.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        string? type = null;
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                type = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && type == "input.requested")
            {
                using var data = JsonDocument.Parse(line[6..]);
                return data.RootElement.GetProperty("data").GetProperty("requestId").GetString()!;
            }
        }

        throw new InvalidOperationException("The run's events ended without the input it waits for.");
    }

    private static async Task<List<List<string>>> RetrieveAsync(PrismRagClient client, string dataset)
    {
        var ranked = new List<List<string>>();
        foreach (var (_, _, question) in _runbook)
        {
            var answer = await OkAsync(client, HttpMethod.Post, "api/v1/retrieval", new { question, datasets = new[] { dataset } });
            ranked.Add([.. answer.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!)]);
        }

        return ranked;
    }

    // A cold backup: a copy of the database, and of the folder of files, taken with every host stopped.
    private async Task<string> BackupAsync()
    {
        var name = new NpgsqlConnectionStringBuilder(_database).Database!;
        var backup = $"{name}_backup";
        NpgsqlConnection.ClearAllPools();
        await _server.ExecuteAsync("postgres", $"SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = '{name}'", Cancellation);
        await _server.ExecuteAsync("postgres", $"CREATE DATABASE \"{backup}\" TEMPLATE \"{name}\"", Cancellation);
        Copy(Files, Path.Combine(_work.FullName, "blobs-backup"));
        return backup;
    }

    // The database and the files replaced by the backup's.
    private async Task RestoreAsync(string backup)
    {
        var name = new NpgsqlConnectionStringBuilder(_database).Database!;
        NpgsqlConnection.ClearAllPools();
        await _server.ExecuteAsync("postgres", $"DROP DATABASE \"{name}\" WITH (FORCE)", Cancellation);
        await _server.ExecuteAsync("postgres", $"CREATE DATABASE \"{name}\" TEMPLATE \"{backup}\"", Cancellation);
        Directory.Delete(Files, recursive: true);
        Copy(Path.Combine(_work.FullName, "blobs-backup"), Files);
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static string Configuration() =>
        AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";

    private static async Task<(int ExitCode, string Output)> DotnetWithEnvironmentAsync(string[] arguments, Dictionary<string, string> environment)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in environment)
        {
            start.Environment[name] = value;
        }

        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("The migrator could not be started.");
        var output = process.StandardOutput.ReadToEndAsync(Cancellation);
        var error = process.StandardError.ReadToEndAsync(Cancellation);
        await process.WaitForExitAsync(Cancellation);
        return (process.ExitCode, $"{await output}\n{await error}");
    }

    private static List<Dictionary<object, object?>> Yaml(string path)
    {
        var deserializer = new DeserializerBuilder().Build();
        using var reader = new StringReader(File.ReadAllText(path));
        var parser = new Parser(reader);
        parser.Consume<StreamStart>();
        var documents = new List<Dictionary<object, object?>>();
        while (parser.Accept<DocumentStart>(out _))
        {
            if (deserializer.Deserialize<Dictionary<object, object?>>(parser) is { } document)
            {
                documents.Add(document);
            }
        }

        return documents;
    }

    private static Dictionary<object, object?> Map(object? node) => (Dictionary<object, object?>)node!;

    [GeneratedRegex(@"\((?<metric>[a-z_]+)\)\s*>\s*(?<threshold>\d+(\.\d+)?)\s*$")]
    private static partial Regex AlertExpression();

    [GeneratedRegex(@"^(?<module>[A-Za-z][\w.-]*): (?<state>applied \d+|up to date)\r?$", RegexOptions.Multiline)]
    private static partial Regex MigratorLine();

    /// <summary>Writes a host's heartbeats with its id followed by a suffix.</summary>
    private sealed class SuffixedHeartbeats(IHostHeartbeatWriter inner, string suffix) : IHostHeartbeatWriter
    {
        public Task WriteAsync(HostHeartbeat heartbeat, CancellationToken cancellationToken) =>
            inner.WriteAsync(heartbeat with { HostId = $"{heartbeat.HostId}:{suffix}" }, cancellationToken);
    }

    /// <summary>Listens to the meter of the jobs: the attributes each instrument measured with.</summary>
    private sealed class MetricRecorder : IDisposable
    {
        private readonly System.Diagnostics.Metrics.MeterListener _listener = new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Instrument, string Tags), double> _measured = new();

        public MetricRecorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == TelemetryCatalog.JobsMeter)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument.Name, value, tags));
            _listener.Start();
        }

        public bool Measured(string instrument, string tags)
        {
            _listener.RecordObservableInstruments();
            return _measured.Keys.Any(key => key.Instrument == instrument && key.Tags.Contains(tags, StringComparison.Ordinal));
        }

        public void Dispose() => _listener.Dispose();

        private void Record(string instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var text = string.Join(';', tags.ToArray().Select(tag => $"{tag.Key}={tag.Value}"));
            _measured[(instrument, text)] = value;
        }
    }
}

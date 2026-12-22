using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// The Standard profile with every dependency in a container of its own, for the chaos tier (WP-9.9): PostgreSQL, Qdrant as
/// the search store, the S3-compatible object store for the files, NATS as the queue's broker, two API replicas on ports of
/// their own and two workers. Each service has a memory limit and the label <c>prismrag.test=chaos</c>; the project's
/// name is this run's own, and <see cref="ContainerAsync(string, int)"/> refuses any container of another project, so that
/// a test kills, pauses or cuts off only what it started. Ingestion leases are short, so that a dead worker's job is
/// taken over within a minute.
/// </summary>
public sealed class ChaosComposeFixture : ComposeFixture, IAsyncLifetime
{
    /// <summary>The label every container of the deployment carries.</summary>
    public const string Label = "prismrag.test=chaos";

    private ServiceProvider? _services;
    private int _turn;

    /// <summary>The port of the second API replica.</summary>
    public int SecondPort { get; } = FreePort();

    /// <summary>The two API replicas' addresses.</summary>
    public IReadOnlyList<Uri> ApiAddresses => [Address, new Uri($"http://localhost:{SecondPort}/")];

    /// <summary>The key the tests' traffic carries, in the administrator's workspace.</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>The clients of the tests' traffic.</summary>
    public IHttpClientFactory Clients => (_services ?? throw new InvalidOperationException("The fixture was not started.")).GetRequiredService<IHttpClientFactory>();

    protected override string Profile => "standard";

    protected override TimeSpan WaitFor => TimeSpan.FromMinutes(6);

    protected override IEnumerable<(string Image, string Project)> Images =>
    [
        .. base.Images,
        ("worker", "src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj"),
    ];

    protected override IReadOnlyList<string> ProfileFiles => ["objectstore.env.example"];

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["COMPOSE_PROFILES"] = "qdrant,s3,nats",
        ["PRISMRAG_SEARCH_PROVIDER"] = "qdrant",
        ["PRISMRAG_BLOB_PROVIDER"] = "s3",
        ["PRISMRAG_QUEUE_PROVIDER"] = "nats",
        ["PRISMRAG_WORKER_REPLICAS"] = "2",
        ["PRISMRAG_WORKER_MEMORY"] = "1g",
        ["PRISMRAG_INGESTION_CONCURRENCY"] = "2",
        ["POSTGRES_SHARED_BUFFERS"] = "128MB",
    };

    protected override string TestOverride
    {
        get
        {
            const string Host = """
                    extra_hosts: ["host.docker.internal:host-gateway"]
                    labels: { prismrag.test: chaos }
                """;
            return $$"""
                services:
                  postgres:
                    mem_limit: 1g
                    labels: { prismrag.test: chaos }
                  qdrant:
                    mem_limit: 512m
                    labels: { prismrag.test: chaos }
                  objectstore:
                    mem_limit: 768m
                    labels: { prismrag.test: chaos }
                  nats:
                    mem_limit: 256m
                    labels: { prismrag.test: chaos }
                  api:
                    mem_limit: 768m
                {{Host}}
                    environment:
                      PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
                  api-2:
                    extends: { file: compose.yaml, service: api }
                    ports: !override ["{{SecondPort.ToString(CultureInfo.InvariantCulture)}}:8080"]
                    depends_on:
                      postgres: { condition: service_healthy }
                      migrator: { condition: service_completed_successfully }
                      volumes-init: { condition: service_completed_successfully }
                      qdrant: { condition: service_healthy }
                      objectstore: { condition: service_healthy }
                      nats: { condition: service_healthy }
                    mem_limit: 768m
                {{Host}}
                    environment:
                      PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
                  worker:
                {{Host}}
                    environment:
                      PrismRag__Models__Http__AllowedHosts__0: host.docker.internal
                      PrismRag__Jobs__Queues__ingestion__VisibilityTimeout: '00:00:20'
                """;
        }
    }

    public override async ValueTask InitializeAsync()
    {
        await base.InitializeAsync();
        _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        var administrator = await Journey.AdministratorAsync(this);
        foreach (var setting in new[] { "ratelimit.management_per_minute", "ratelimit.inference_per_minute", "ratelimit.inference_concurrency_per_workspace", "ratelimit.upload_concurrency_per_workspace" })
        {
            await Journey.SendAsync(administrator, HttpMethod.Put, $"api/v1/admin/settings/{setting}", new { value = 1_000_000 });
        }
        await Journey.ModelsAsync(administrator, this);
        var key = await Journey.SendAsync(administrator, HttpMethod.Post, "api/v1/api-keys", new { name = "chaos", scopes = new[] { "datasets:read", "datasets:write", "chat:use" } });
        Key = key.GetProperty("secret").GetString()!;

        // A first document, so that the tests meet a deployment whose subscriptions and workers are warm: on a new
        // deployment the first ingestion waited minutes for its parse to start.
        var dataset = (await JsonAsync(HttpMethod.Post, "api/v1/datasets", new { name = "chaos warm-up" })).GetProperty("id").GetString()!;
        var (status, document) = await UploadAsync(ApiAddresses[0], dataset, "warm-up.txt", Text("warmup", 2));
        if (status != HttpStatusCode.Created)
        {
            throw new InvalidOperationException($"The warm-up upload answered {status}.");
        }

        await IngestedAsync(dataset, [document!], TimeSpan.FromMinutes(8));
    }

    /// <summary>Takes the deployment down, and the tests' clients with it.</summary>
    public new async ValueTask DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    /// <summary>
    /// The id of the n-th container (from 1) of a service of this deployment, checked to belong to this run's project:
    /// nothing else may be killed, paused or cut off.
    /// </summary>
    public async Task<string> ContainerAsync(string service, int index)
    {
        var ids = (await ComposeAsync("ps", "-a", "-q", service)).Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var id in ids)
        {
            var labels = (await DockerAsync(["inspect", "-f", "{{index .Config.Labels \"com.docker.compose.project\"}} {{index .Config.Labels \"com.docker.compose.container-number\"}}", id])).Output.Trim().Split(' ');
            if (labels[0] != Project)
            {
                throw new InvalidOperationException($"The container {id} belongs to the project {labels[0]}, not to this run's {Project}.");
            }

            if (labels.Length > 1 && labels[1] == index.ToString(CultureInfo.InvariantCulture))
            {
                return id;
            }
        }

        throw new InvalidOperationException($"The deployment has no container {index} of {service}.");
    }

    /// <summary>Runs <c>docker</c> on a container of this deployment, and fails when it fails.</summary>
    public async Task<string> OnContainerAsync(string verb, string service, int index = 1, params string[] arguments)
    {
        var container = await ContainerAsync(service, index);
        var result = await DockerAsync([verb, .. arguments, container]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker {verb} {service}-{index} failed: {result.Output}");
        }

        return container;
    }

    /// <summary>The name of the deployment's network given, such as <c>backend</c>.</summary>
    public string Network(string name) => $"{Project}_{name}";

    /// <summary>Waits until a container of the deployment is healthy again.</summary>
    public async Task HealthyAsync(string service, int index, TimeSpan within)
    {
        var container = await ContainerAsync(service, index);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var status = (await DockerAsync(["inspect", "-f", "{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}", container])).Output.Trim();
            if (status is "healthy" or "running" && status != "starting")
            {
                return;
            }

            clock.Elapsed.Should().BeLessThan(within, $"{service}-{index} is healthy again (it is {status})");
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A request with the tests' key, to the replica given.</summary>
    public HttpRequestMessage Request(HttpMethod method, Uri replica, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, new Uri(replica, path)) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Key);
        return request;
    }

    /// <summary>
    /// Sends a request to the replicas in turn, as a balancer would: a replica that does not answer is skipped for the
    /// next. The response, or null when none answered.
    /// </summary>
    public async Task<HttpResponseMessage?> SendAsync(Func<Uri, HttpRequestMessage> request, IReadOnlyList<Uri>? replicas = null, TimeSpan? timeout = null)
    {
        replicas ??= ApiAddresses;
        var start = Interlocked.Increment(ref _turn);
        for (var attempt = 0; attempt < replicas.Count; attempt++)
        {
            using var client = Clients.CreateClient();
            client.Timeout = timeout ?? TimeSpan.FromSeconds(60);
            using var message = request(replicas[(start + attempt) % replicas.Count]);
            try
            {
                return await client.SendAsync(message, TestContext.Current.CancellationToken);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !TestContext.Current.CancellationToken.IsCancellationRequested)
            {
                // This replica did not answer; the next one is tried.
            }
        }

        return null;
    }

    /// <summary>The JSON of a request that must succeed, sent to the replicas in turn.</summary>
    public async Task<JsonElement> JsonAsync(HttpMethod method, string path, object? body = null)
    {
        using var response = await SendAsync(replica => Request(method, replica, path, body)) ?? throw new HttpRequestException($"No replica answered {method} {path}.");
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {path} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Uploads one text file to the replica given, parsed on arrival; the response's status, or null when it did not answer.</summary>
    public async Task<(HttpStatusCode? Status, string? Document)> UploadAsync(Uri replica, string dataset, string name, byte[] content, TimeSpan? timeout = null)
    {
        using var client = Clients.CreateClient();
        client.Timeout = timeout ?? TimeSpan.FromSeconds(60);
        using var body = new MultipartFormDataContent();
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        body.Add(part, "files", name);
        using var request = Request(HttpMethod.Post, replica, $"api/v1/datasets/{dataset}/documents?autoParse=true");
        request.Content = body;
        try
        {
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            if (response.StatusCode != HttpStatusCode.Created)
            {
                return (response.StatusCode, null);
            }

            var created = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            return (response.StatusCode, created[0].GetProperty("id").GetString());
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    /// <summary>A text document of the paragraphs given, each naming the word given.</summary>
    public static byte[] Text(string word, int paragraphs) =>
        Encoding.UTF8.GetBytes(string.Join("\n\n", Enumerable.Range(1, paragraphs).Select(number => $"Paragraph {number} of {word}: the {word} survey records the harbour, the ridge and the meadow of section {number} in the quarterly review of the north estate.")));

    /// <summary>Waits until the documents given have all been ingested; fails on one that failed, or on the time.</summary>
    public async Task<IReadOnlyList<JsonElement>> IngestedAsync(string dataset, IReadOnlyCollection<string> documents, TimeSpan within)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var listed = await JsonAsync(HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=200");
            var mine = listed.GetProperty("items").EnumerateArray().Where(item => documents.Contains(item.GetProperty("id").GetString()!)).ToList();
            mine.Where(item => item.GetProperty("status").GetString() == "failed").Should().BeEmpty("no document is lost to the fault");
            if (mine.Count == documents.Count && mine.All(item => item.GetProperty("status").GetString() == "succeeded"))
            {
                return mine;
            }

            clock.Elapsed.Should().BeLessThan(within, "every accepted document is ingested: {0}", string.Join(", ", mine.GroupBy(item => item.GetProperty("status").GetString()).Select(group => $"{group.Count()} {group.Key}")));
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }
    }

    /// <summary>
    /// Whether each document's chunks are its own once, as retrieval finds them: no chunk written twice by work done
    /// again. Each document of a test names a word of its own in every paragraph.
    /// </summary>
    public async Task NoChunkTwiceAsync(string dataset, IReadOnlyList<string> documents, Func<int, string> word)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(word);
        for (var index = 0; index < documents.Count; index++)
        {
            var found = await JsonAsync(HttpMethod.Post, "api/v1/retrieval", new { question = word(index), datasets = new[] { dataset }, settings = new { topN = 64, rerankCandidates = 64, similarityThreshold = 0.0 } });
            var texts = found.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()).ToList();
            texts.Should().NotBeEmpty("the dataset is searchable").And.OnlyHaveUniqueItems("a document ingested again after a fault holds its chunks once");
            texts.Should().Contain(text => text!.Contains(word(index), StringComparison.Ordinal), $"the chunks of {documents[index]} are found");
        }
    }
}

/// <summary>The chaos tests that share one deployment, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class ChaosComposeDeployment : ICollectionFixture<ChaosComposeFixture>
{
    public const string Name = "Chaos deployment";
}

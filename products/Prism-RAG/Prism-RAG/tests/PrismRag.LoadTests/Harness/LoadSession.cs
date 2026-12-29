using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;

namespace PrismRag.LoadTests.Harness;

/// <summary>
/// The public API as a load run uses it (design 10 §3: a load driver over the public API). The administrator connects
/// once, raises the management rate limit as an operator running a load test would, and makes an API key in each tenant
/// of the run for its traffic. The models are Prism Gateway's: the deployment's connection to the simulated model and its
/// default chat and embedding models are settings of the deployment (C2.3), not something a tenant makes. The traffic
/// goes through clients of <see cref="IHttpClientFactory"/>, spread over the API replicas the deployment lists.
/// </summary>
public sealed class LoadSession : IAsyncDisposable
{
    /// <summary>The name of the deployment's Prism Gateway connection to the simulated model.</summary>
    public const string Connection = "simulated";

    /// <summary>The management rate limit, a minute, of a load run: high enough that the run measures latency, not the limiter.</summary>
    public const int RunRateLimit = 1_000_000;

    private readonly ServiceProvider _services;
    private readonly List<LoadWorkspace> _workspaces = [];
    private long _next;

    private LoadSession(ILoadDeployment deployment, PrismRagClient administrator, ServiceProvider services, LoadRecorder recorder)
    {
        Deployment = deployment;
        Administrator = administrator;
        _services = services;
        Recorder = recorder;
    }

    /// <summary>The deployment.</summary>
    public ILoadDeployment Deployment { get; }

    /// <summary>The signed-in administrator.</summary>
    public PrismRagClient Administrator { get; }

    /// <summary>The run's recorder.</summary>
    public LoadRecorder Recorder { get; }

    /// <summary>Connects as the administrator, with their token, and lifts the management rate limit.</summary>
    public static async Task<LoadSession> OpenAsync(ILoadDeployment deployment, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deployment);
        var address = deployment.ApiAddresses[0];
        var administrator = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = address, MaxRetries = 0, ApiKey = deployment.Administrator.Token(null) });
        var services = new ServiceCollection();
        services.AddHttpClient("load", client => client.Timeout = TimeSpan.FromMinutes(10))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseCookies = false, MaxConnectionsPerServer = 4_096, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        var session = new LoadSession(deployment, administrator, services.BuildServiceProvider(), new LoadRecorder(TimeProvider.System));
        await session.SetRateLimitAsync(RunRateLimit, cancellationToken).ConfigureAwait(false);
        return session;
    }

    /// <summary>
    /// Sets the management API's and the inference routes' rate limits, a minute per credential, and the inference
    /// requests and uploads a workspace may have in flight (WP-9.10) to the same, so that the load is not refused.
    /// </summary>
    public async Task SetRateLimitAsync(int perMinute, CancellationToken cancellationToken)
    {
        foreach (var setting in new[] { "ratelimit.management_per_minute", "ratelimit.inference_per_minute", "ratelimit.inference_concurrency_per_workspace", "ratelimit.upload_concurrency_per_workspace" })
        {
            await AdministerAsync(HttpMethod.Put, $"rag/v1/admin/settings/{setting}", null, new { value = perMinute }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The tenant of the name given, which the deployment's identity provider names (C3.4), and a key of this run for its
    /// traffic. Its models are the deployment's defaults through Prism Gateway, so nothing else is made.
    /// </summary>
    public async Task<LoadWorkspace> WorkspaceAsync(string name, CancellationToken cancellationToken)
    {
        var id = Deployment.Administrator.Tenant(name);
        var key = await AdministerAsync(HttpMethod.Post, "rag/v1/api-keys", id, new { name = $"load {name}", scopes = new[] { "datasets:read", "datasets:write", "admin" } }, cancellationToken).ConfigureAwait(false);
        var workspace = new LoadWorkspace(this, id, key.GetProperty("key").GetProperty("id").GetString()!, key.GetProperty("secret").GetString()!);
        _workspaces.Add(workspace);
        return workspace;
    }

    /// <summary>A client of the factory for the next API replica, round robin.</summary>
    public HttpClient Client()
    {
        var addresses = Deployment.ApiAddresses;
        var client = _services.GetRequiredService<IHttpClientFactory>().CreateClient("load");
        client.BaseAddress = addresses[(int)(Interlocked.Increment(ref _next) % addresses.Count)];
        return client;
    }

    /// <summary>A client of the factory for the API replica given.</summary>
    public HttpClient Client(Uri address)
    {
        var client = _services.GetRequiredService<IHttpClientFactory>().CreateClient("load");
        client.BaseAddress = address;
        return client;
    }

    /// <summary>A request of the administrator, in a workspace when one is given; the response's body.</summary>
    public async Task<JsonElement> AdministerAsync(HttpMethod method, string path, string? workspace, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        if (workspace is not null)
        {
            request.Headers.Add("X-Workspace-Id", workspace);
        }

        // The administrator's token for the tenant the request acts in.
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Deployment.Administrator.Token(workspace));
        using var response = await Administrator.Http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await LoadWorkspace.EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var workspace in _workspaces)
        {
            try
            {
                await AdministerAsync(HttpMethod.Delete, $"rag/v1/api-keys/{workspace.KeyId}", workspace.Id, null, CancellationToken.None).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                // A deployment that stopped keeps the key; it carries only this run's name.
            }
        }

        Administrator.Dispose();
        await _services.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>The counts of a dataset's documents by state.</summary>
/// <param name="Succeeded">Parsed and indexed.</param>
/// <param name="Failed">Failed.</param>
/// <param name="Chunks">The chunks of their active generations.</param>
public sealed record IngestionState(long Succeeded, long Failed, long Chunks);

/// <summary>What a streamed answer took, as the client saw it and as the simulated model saw it.</summary>
/// <param name="Outcome">How the request ended.</param>
/// <param name="TimeToFirstToken">From the request to the first answer text read.</param>
/// <param name="OverheadBeforeModel">From the request to the model's receipt of it.</param>
/// <param name="RelayDelays">For each token, from the model's write to the client's read; the first is RAG-PERF-6's delay.</param>
/// <param name="LastEventId">The id of the last event read.</param>
/// <param name="Completed">Whether the stream ended with <c>answer.completed</c>.</param>
/// <param name="Error">The data of the stream's error event, when it had one.</param>
public sealed record AnswerResult(Outcome Outcome, TimeSpan? TimeToFirstToken, TimeSpan? OverheadBeforeModel, IReadOnlyList<TimeSpan> RelayDelays, long LastEventId, bool Completed, string? Error = null) : IMeasured
{
    /// <summary>From the model's first token to the client's read of the first content event (RAG-PERF-6).</summary>
    public TimeSpan? FirstTokenAfterModel => RelayDelays.Count > 0 ? RelayDelays[0] : null;
}

/// <summary>A tenant workspace of a run and the requests its traffic makes, each through a client of the factory.</summary>
public sealed class LoadWorkspace
{
    private readonly LoadSession _session;
    private readonly string _secret;

    internal LoadWorkspace(LoadSession session, string id, string keyId, string secret)
    {
        _session = session;
        Id = id;
        KeyId = keyId;
        _secret = secret;
    }

    private long _empty;

    /// <summary>The workspace's id.</summary>
    public string Id { get; }

    /// <summary>The retrievals that found no passage above the similarity threshold.</summary>
    public long EmptyRetrievals => Interlocked.Read(ref _empty);

    /// <summary>The id of the run's key.</summary>
    public string KeyId { get; }

    /// <summary>The dataset of the name given, made the first time with the corpus's chunk size; its id.</summary>
    public async Task<string> DatasetAsync(string name, CancellationToken cancellationToken)
    {
        var datasets = await SendAsync(HttpMethod.Get, $"rag/v1/datasets?limit=200&search={Uri.EscapeDataString(name)}", null, cancellationToken).ConfigureAwait(false);
        var found = datasets.GetProperty("items").EnumerateArray().FirstOrDefault(item => item.GetProperty("name").GetString() == name);
        if (found.ValueKind != JsonValueKind.Undefined)
        {
            return found.GetProperty("id").GetString()!;
        }

        // The corpus's chunk size is a template that extends the general method's, pinned on the dataset.
        var template = TemplateOf(name);
        var document = new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages = new { chunk = new { chunker = "token", chunkSize = ReferenceCorpus.ChunkSize, overlapPercent = 0, delimiters = "\n!?;" } } };
        var draft = await SendAsync(HttpMethod.Put, $"rag/v1/templates/ingestion/{template}/draft", new { baseHash = (string?)null, document }, cancellationToken).ConfigureAwait(false);
        await SendAsync(HttpMethod.Post, $"rag/v1/templates/ingestion/{template}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() }, cancellationToken).ConfigureAwait(false);
        return (await SendAsync(HttpMethod.Post, "rag/v1/datasets", new { name, templates = new[] { template } }, cancellationToken).ConfigureAwait(false)).GetProperty("id").GetString()!;
    }

    /// <summary>The name of the ingestion template <see cref="DatasetAsync"/> pins on the dataset of the name given.</summary>
    public static string TemplateOf(string dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        return "load-" + new string([.. dataset.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant)]);
    }

    /// <summary>Uploads documents to a dataset, parsed on arrival, in requests of <paramref name="batch"/> files.</summary>
    public async Task UploadAsync(string dataset, IEnumerable<CorpusDocument> documents, CancellationToken cancellationToken, int batch = 30, string operation = "upload")
    {
        ArgumentNullException.ThrowIfNull(documents);
        foreach (var files in documents.Chunk(batch))
        {
            var outcome = await _session.Recorder.MeasureAsync(operation, async token => await UploadBatchAsync(dataset, files, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            if (outcome is null || outcome.Kind != OutcomeKind.Ok)
            {
                throw new InvalidOperationException($"An upload failed: {string.Join(", ", _session.Recorder.Stats(operation).Errors.Keys)}");
            }
        }
    }

    /// <summary>One upload request of the files given; how it ended.</summary>
    public async Task<Outcome> UploadBatchAsync(string dataset, IReadOnlyCollection<CorpusDocument> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var body = new MultipartFormDataContent();
        foreach (var file in files)
        {
            var content = new ByteArrayContent(file.Content);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Add(content, "files", file.FileName);
        }

        using var request = Request(HttpMethod.Post, $"rag/v1/datasets/{dataset}/documents?autoParse=true");
        request.Content = body;
        using var client = _session.Client();
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return Outcome.FromResponse(response);
    }

    /// <summary>The dataset's documents by state, and its chunks.</summary>
    public async Task<IngestionState> StateAsync(string dataset, CancellationToken cancellationToken)
    {
        async Task<long> CountAsync(string status) =>
            (await SendAsync(HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents?status={status}&limit=1&includeTotal=true", null, cancellationToken).ConfigureAwait(false)).GetProperty("total").GetInt64();

        var stats = (await SendAsync(HttpMethod.Get, $"rag/v1/datasets/{dataset}", null, cancellationToken).ConfigureAwait(false)).GetProperty("stats");
        return new IngestionState(await CountAsync("succeeded").ConfigureAwait(false), await CountAsync("failed").ConfigureAwait(false), stats.GetProperty("chunks").GetInt64());
    }

    /// <summary>Waits until the dataset holds the documents given, all ingested; the state then.</summary>
    /// <exception cref="TimeoutException">They did not ingest within the time given.</exception>
    /// <exception cref="InvalidOperationException">A document failed.</exception>
    public async Task<IngestionState> IngestedAsync(string dataset, long documents, TimeSpan within, CancellationToken cancellationToken)
    {
        var clock = TimeProvider.System;
        var started = clock.GetTimestamp();
        while (true)
        {
            var state = await StateAsync(dataset, cancellationToken).ConfigureAwait(false);
            if (state.Failed > 0)
            {
                throw new InvalidOperationException($"{state.Failed} documents of the dataset failed to ingest.");
            }

            if (state.Succeeded >= documents)
            {
                return state;
            }

            if (clock.GetElapsedTime(started) > within)
            {
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"{state.Succeeded} of {documents} documents ingested within {within}."));
            }

            await Task.Delay(TimeSpan.FromSeconds(1), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A hybrid retrieval of NFR-PERF-001 (RAG-PERF-1): 64 candidates scored, no reranker, the first eight returned; how
    /// it ended. With a strategy, the same request asked of that strategy with its settings (RAG-PERF-7).
    /// </summary>
    public async Task<Outcome> RetrieveAsync(string dataset, string question, CancellationToken cancellationToken, string? strategy = null, object? strategySettings = null)
    {
        using var request = Request(HttpMethod.Post, "rag/v1/retrieval");
        request.Content = JsonContent.Create(new { question, datasets = new[] { dataset }, settings = new { topN = 8, rerankCandidates = 64 }, strategy, strategySettings });
        using var client = _session.Client();
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var outcome = Outcome.FromResponse(response);
        if (outcome.Kind == OutcomeKind.Ok)
        {
            // An answer without a passage above the similarity threshold is an answer; it is counted, not failed.
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
            if (body.GetProperty("chunks").GetArrayLength() == 0)
            {
                Interlocked.Increment(ref _empty);
            }
        }

        return outcome;
    }

    /// <summary>
    /// A test of a stored template on a text (<c>POST /templates:test</c>, L04 section 8); how it ended. A tenant runs a
    /// bounded number of tests a minute, so under load most are refused with 429, which is backpressure, not an error.
    /// </summary>
    public async Task<Outcome> TestTemplateAsync(string template, string text, CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Post, "rag/v1/templates:test");
        request.Content = JsonContent.Create(new { template = new { reference = template, kind = "ingestion" }, sample = new { text, fileName = "sample.txt" } });
        using var client = _session.Client();
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var outcome = Outcome.FromResponse(response);
        if (outcome.Kind == OutcomeKind.Ok)
        {
            // A test answers 200 with each stage's status; a stage that failed fails the test.
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken).ConfigureAwait(false);
            if (body.GetProperty("stages").EnumerateArray().Any(stage => stage.GetProperty("status").GetString() == "failed"))
            {
                return new Outcome(OutcomeKind.ServerError, response.StatusCode);
            }
        }

        return outcome;
    }

    /// <summary>The steps of one retrieval and their times, from the retrieval's trace, as <c>step=ms</c> pairs.</summary>
    public async Task<string> TraceAsync(string dataset, string question, CancellationToken cancellationToken)
    {
        var body = await SendAsync(HttpMethod.Post, "rag/v1/retrieval", new { question, datasets = new[] { dataset }, settings = new { topN = 8, rerankCandidates = 64 }, includeTrace = true }, cancellationToken).ConfigureAwait(false);
        return string.Join(", ", body.GetProperty("trace").GetProperty("steps").EnumerateArray().Select(step => string.Create(CultureInfo.InvariantCulture, $"{step.GetProperty("id").GetString()}={step.GetProperty("durationMs").GetDouble():0.#}")));
    }

    /// <summary>
    /// A question answered from the dataset (<c>POST /answers</c>), streamed: the time to the first token, and, from the
    /// simulated model's record of the call, the platform's time before the model and the relay's delay on each token,
    /// the first of which is RAG-PERF-6's. Nothing of an answer is stored, so a broken stream is asked again, not resumed.
    /// </summary>
    public async Task<AnswerResult> AnswerAsync(string dataset, string question, CancellationToken cancellationToken)
    {
        var clock = TimeProvider.System;
        var id = Guid.CreateVersion7().ToString("N")[..16];
        var model = _session.Deployment.Model;
        using var request = Request(HttpMethod.Post, "rag/v1/answers");
        request.Content = JsonContent.Create(new { question = $"{question} {SimulatedModelEndpoint.Marker(id)}", datasets = new[] { dataset }, stream = true });
        using var client = _session.Client();
        var sent = clock.GetTimestamp();
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var outcome = Outcome.FromResponse(response);
        if (outcome.Kind != OutcomeKind.Ok)
        {
            return new AnswerResult(outcome, null, null, [], 0, false);
        }

        TimeSpan? first = null;
        var reads = new List<long>();
        long lastId = 0;
        var completed = false;
        string? error = null;
        try
        {
            await foreach (var item in SseReader.ReadAsync(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false))
            {
                var read = clock.GetTimestamp();
                lastId = item.Id == 0 ? lastId : item.Id;
                if (item.Type == "content.delta")
                {
                    first ??= clock.GetElapsedTime(sent, read);

                    // A delta may carry several of the model's tokens when they arrive together; each counts as read now.
                    using var data = JsonDocument.Parse(item.Data);
                    var text = data.RootElement.TryGetProperty("data", out var inner) && inner.TryGetProperty("text", out var nested) ? nested.GetString() : data.RootElement.TryGetProperty("text", out var flat) ? flat.GetString() : null;
                    var tokens = Math.Max(1, (text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
                    for (var token = 0; token < tokens; token++)
                    {
                        reads.Add(read);
                    }
                }
                else if (item.Type == "answer.completed")
                {
                    completed = true;
                }
                else if (item.Type == "error")
                {
                    outcome = new Outcome(OutcomeKind.ServerError, HttpStatusCode.OK);
                    error = item.Data;
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            // The stream broke: what was read so far, and its last event id to resume from, is the result.
            outcome = new Outcome(OutcomeKind.Exception);
        }

        TimeSpan? overhead = null;
        var delays = new List<TimeSpan>();
        if (model.TryTake(id, out var call) && call is not null)
        {
            overhead = clock.GetElapsedTime(sent, call.Received);
            for (var token = 0; token < Math.Min(reads.Count, call.TokensEmitted.Count); token++)
            {
                delays.Add(clock.GetElapsedTime(call.TokensEmitted[token], reads[token]));
            }
        }

        return new AnswerResult(completed ? outcome : outcome.Kind == OutcomeKind.Ok ? new Outcome(OutcomeKind.ServerError, HttpStatusCode.OK) : outcome, first, overhead, delays, lastId, completed, error);
    }

    /// <summary>A request of the run's key, with a JSON body; the response's body, which must be a success.</summary>
    public async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = Request(method, path);
        request.Content = body is null ? null : JsonContent.Create(body);
        using var client = _session.Client();
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A request of the run's key, timed and counted under the operation's name.</summary>
    public async Task<Outcome?> MeasureAsync(string operation, HttpMethod method, string path, object? body, CancellationToken cancellationToken) =>
        await _session.Recorder.MeasureAsync(
            operation,
            async token =>
            {
                using var request = Request(method, path);
                request.Content = body is null ? null : JsonContent.Create(body);
                using var client = _session.Client();
                using var response = await client.SendAsync(request, token).ConfigureAwait(false);
                return Outcome.FromResponse(response);
            },
            cancellationToken).ConfigureAwait(false);

    /// <summary>A request carrying the run's key.</summary>
    public HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _secret);
        return request;
    }

    internal static async Task<JsonElement> EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"{(int)response.StatusCode} from {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}: {text}", null, response.StatusCode);
        }

        return text.Length == 0 ? default : JsonElement.Parse(text).Clone();
    }
}

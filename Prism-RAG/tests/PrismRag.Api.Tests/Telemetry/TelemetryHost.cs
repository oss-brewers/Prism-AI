using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Api.Tests.Telemetry;

[CollectionDefinition(Name)]
public sealed class TelemetryDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Telemetry database";
}

/// <summary>A log record as an exporter saw it, copied: the SDK reuses its records.</summary>
/// <param name="Category">The logger's category.</param>
/// <param name="Message">The formatted message.</param>
/// <param name="Attributes">The attributes, as text.</param>
/// <param name="Exception">The exception's text, when there is one.</param>
/// <param name="TraceId">The trace the record was written in.</param>
public sealed record CapturedLog(string? Category, string? Message, IReadOnlyList<KeyValuePair<string, string?>> Attributes, string? Exception, ActivityTraceId TraceId)
{
    /// <summary>Everything the record says, as one text.</summary>
    public string Text => string.Join('\n', new[] { Category, Message, Exception }.Concat(Attributes.Select(attribute => $"{attribute.Key}={attribute.Value}")));
}

/// <summary>
/// What a host's telemetry pipeline hands its exporters: every span that ended (of any host in the process, as the
/// activity listeners are shared) and the host's own log records. It is added after the host's registrations, so it
/// sees each span and record after Prism-RAG's processors, as an exporter does.
/// </summary>
public sealed class TelemetryCapture
{
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ConcurrentQueue<CapturedLog> _logs = new();

    public IReadOnlyList<Activity> Spans => [.. _spans];

    public IReadOnlyList<CapturedLog> Logs => [.. _logs];

    /// <summary>The spans of a trace.</summary>
    public IReadOnlyList<Activity> Trace(ActivityTraceId trace) => [.. _spans.Where(span => span.TraceId == trace)];

    /// <summary>Everything a span says, as one text: its name, attributes, status and events.</summary>
    public static string TextOf(Activity span)
    {
        ArgumentNullException.ThrowIfNull(span);
        var text = new StringBuilder().Append(span.DisplayName).Append('\n').Append(span.StatusDescription).Append('\n');
        foreach (var tag in span.TagObjects)
        {
            text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
        }

        foreach (var spanEvent in span.Events)
        {
            text.Append(spanEvent.Name).Append('\n');
            foreach (var tag in spanEvent.Tags)
            {
                text.Append(tag.Key).Append('=').Append(tag.Value).Append('\n');
            }
        }

        return text.ToString();
    }

    public void Configure(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new SpanCollector(this)));
        builder.Services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new LogCollector(this)));
    }

    private sealed class SpanCollector(TelemetryCapture capture) : BaseProcessor<Activity>
    {
        public override void OnEnd(Activity data) => capture._spans.Enqueue(data);
    }

    private sealed class LogCollector(TelemetryCapture capture) : BaseProcessor<LogRecord>
    {
        public override void OnEnd(LogRecord data)
        {
            var attributes = (data.Attributes ?? []).Select(attribute => new KeyValuePair<string, string?>(attribute.Key, attribute.Value?.ToString())).ToList();
            capture._logs.Enqueue(new CapturedLog(data.CategoryName, data.FormattedMessage ?? data.Body, attributes, data.Exception?.ToString(), data.TraceId));
        }
    }
}

/// <summary>
/// Listens to every meter of the catalogue from before a host starts: which instruments measured something, and the
/// attributes and values of what they measured.
/// </summary>
public sealed class MetricCapture : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentDictionary<(string Meter, string Instrument), ConcurrentQueue<(double Value, string Tags)>> _measured = new();

    public MetricCapture(IReadOnlyCollection<string> meters)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (meters.Contains(instrument.Meter.Name))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<int>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
        _listener.Start();
    }

    /// <summary>Asks the observable instruments for their values.</summary>
    public void Observe() => _listener.RecordObservableInstruments();

    public bool Measured(string meter, string instrument) => _measured.ContainsKey((meter, instrument));

    /// <summary>Every attribute and value measured, as one text per measurement.</summary>
    public IEnumerable<string> Texts => _measured.SelectMany(entry => entry.Value.Select(measurement => $"{entry.Key.Instrument} {measurement.Value} {measurement.Tags}"));

    public void Dispose() => _listener.Dispose();

    private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var text = new StringBuilder();
        foreach (var tag in tags)
        {
            text.Append(tag.Key).Append('=').Append(tag.Value).Append(';');
        }

        _measured.GetOrAdd((instrument.Meter.Name, instrument.Name), _ => new()).Enqueue((value, text.ToString()));
    }
}

/// <summary>
/// The API host with the ingestion role, the real pipeline (text parser, chunker, standard analyser) and the built-in workflow host, the scripted
/// provider's embedding model and an echoing chat model through the real gateway, an owner, a team, a dataset and an
/// assistant over it; its spans and logs captured.
/// </summary>
public sealed class TelemetryHost : IAsyncDisposable
{
    public const string Email = "telemetry-owner@example.com";

    private TelemetryHost(ApiTestHost host, TelemetryCapture capture)
    {
        Host = host;
        Capture = capture;
    }

    public ApiTestHost Host { get; }

    public TelemetryCapture Capture { get; }

    public string Team { get; private set; } = string.Empty;

    public string Dataset { get; private set; } = string.Empty;

    public string Assistant { get; private set; } = string.Empty;

    /// <summary>The chat model that answers every prompt with itself.</summary>
    public static string EchoModel => $"{ScriptedModelProvider.ChatModel}@echo@{ScriptedModelProvider.ProviderId}";

    public static async Task<TelemetryHost> StartAsync(PostgresFixture server, IReadOnlyDictionary<string, string?>? settings = null, Action<WebApplicationBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(server);
        var capture = new TelemetryCapture();
        var all = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PrismRag:Host:Roles"] = "ingestion",
            ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
            ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
            ["PrismRag:Plugins:Load:Enabled:5"] = "chunking.builtin",
            ["PrismRag:Plugins:Load:Enabled:6"] = "analysis.standard",

            // The built-in workflow host, as a deployment runs, rather than the test toolkit's.
            ["PrismRag:Plugins:Load:Enabled:8"] = PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin.PluginId,
            ["PrismRag:Plugins:WorkflowHost:Provider"] = PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin.ProviderKey,
            ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.200",
            ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.400",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            all[key] = value;
        }

        var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = all,
            Plugins =
            [
                typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                typeof(PrismRag.AI.Runs.InProcess.InProcessWorkflowHostPlugin).Assembly,
            ],
            Configure = builder =>
            {
                configure?.Invoke(builder);
                capture.Configure(builder);
            },
        }, TestContext.Current.CancellationToken);
        var telemetry = new TelemetryHost(host, capture);
        await telemetry.SetUpAsync();
        return telemetry;
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> OwnerAsync(string? workspace = null)
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = workspace ?? Team;
        return client;
    }

    /// <summary>A new team of the owner's with the scripted provider's instances, for a test that needs a second workspace.</summary>
    public async Task<string> TeamAsync(string name)
    {
        using var owner = await OwnerAsync();
        var team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = name }, cancellationToken: TestContext.Current.CancellationToken))!.Id!;
        owner.Workspace = team;
        await InstancesAsync(owner);
        return team;
    }

    /// <summary>A request with a trace context of the test's own, so that its trace can be found.</summary>
    public static (HttpRequestMessage Request, ActivityTraceId Trace) Traced(HttpMethod method, string path, HttpContent? content = null)
    {
        var trace = ActivityTraceId.CreateRandom();
        var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
        request.Headers.TryAddWithoutValidation("traceparent", $"00-{trace.ToHexString()}-{ActivitySpanId.CreateRandom().ToHexString()}-01");
        return (request, trace);
    }

    public static async Task<(HttpStatusCode Status, string Body)> SendAsync(PrismRagClient client, HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(request);
        using (request)
        {
            using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    public static Task<(HttpStatusCode Status, string Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null) =>
        SendAsync(client, new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) });

    /// <summary>Uploads a file to the dataset, to be ingested, under a trace of its own; answers the document's id and the trace.</summary>
    public async Task<(string Document, ActivityTraceId Trace)> UploadAsync(PrismRagClient client, string name, string text)
    {
        ArgumentNullException.ThrowIfNull(client);
        var body = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(text)), "files", name } };
        var (request, trace) = Traced(HttpMethod.Post, $"api/v1/datasets/{Dataset}/documents?autoParse=true", body);
        var (status, answer) = await SendAsync(client, request);
        status.Should().Be(HttpStatusCode.Created, answer);
        return (JsonDocument.Parse(answer).RootElement[0].GetProperty("id").GetString()!, trace);
    }

    /// <summary>Waits until no document of the dataset is queued or running; answers each one's status.</summary>
    public async Task<IReadOnlyList<string>> SettledAsync(PrismRagClient client)
    {
        IReadOnlyList<string> statuses = [];
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                var (status, body) = await SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{Dataset}/documents?limit=100");
                status.Should().Be(HttpStatusCode.OK, body);
                var root = JsonDocument.Parse(body).RootElement;
                statuses = [.. (root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("items")).EnumerateArray().Select(item => item.GetProperty("status").GetString()!)];
                return statuses.Count > 0 && statuses.All(item => item is not ("queued" or "running" or "pending"));
            },
            "the documents to be ingested",
            TimeSpan.FromMinutes(2),
            TestContext.Current.CancellationToken);
        return statuses;
    }

    /// <summary>Asks the assistant a question under a trace of its own; answers the event stream and the trace.</summary>
    public async Task<(string Body, ActivityTraceId Trace)> AskAsync(PrismRagClient client, string question, string? assistant = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        var (request, trace) = Traced(HttpMethod.Post, $"api/v1/assistants/{assistant ?? Assistant}/completions", JsonContent.Create(new { question }));
        var (status, body) = await SendAsync(client, request);
        status.Should().Be(HttpStatusCode.OK, body);
        return (body, trace);
    }

    /// <summary>A test prompt of the playground, under a trace of its own.</summary>
    public static async Task<(HttpStatusCode Status, string Body, ActivityTraceId Trace)> PlaygroundAsync(PrismRagClient client, string prompt)
    {
        ArgumentNullException.ThrowIfNull(client);
        var (request, trace) = Traced(HttpMethod.Post, "api/v1/models/chat", JsonContent.Create(new { model = EchoModel, prompt }));
        var (status, body) = await SendAsync(client, request);
        return (status, body, trace);
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private static async Task InstancesAsync(PrismRagClient owner)
    {
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "echo", apiKey = ScriptedModelProvider.ValidKey, settings = new Dictionary<string, string> { ["mode"] = "echo" } })).Status.Should().Be(HttpStatusCode.Created);
    }

    private async Task SetUpAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = Connect();
        await owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Telemetry team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        await InstancesAsync(owner);
        var (status, dataset) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Handbook", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        status.Should().Be(HttpStatusCode.Created, dataset);
        Dataset = JsonDocument.Parse(dataset).RootElement.GetProperty("id").GetString()!;
        var (created, assistant) = await SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Handbook", chatModel = EchoModel, datasets = new[] { Dataset } });
        created.Should().Be(HttpStatusCode.Created, assistant);
        Assistant = JsonDocument.Parse(assistant).RootElement.GetProperty("id").GetString()!;
    }
}

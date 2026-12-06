using System.Net;
using System.Net.Http.Json;
using System.Text;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Client.Tests;

/// <summary>
/// An API host that ingests with the shipped text parsers and chunkers, embeds with the scripted provider and answers
/// with scripted chat clients; one administrator, whose personal workspace has the scripted embedding model as its
/// default and one dataset.
/// </summary>
public sealed class IngestingHostFixture(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "integrator@example.com";

    private ApiTestHost? _host;

    public ScriptedCompletions Script { get; } = new();

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public string Dataset { get; private set; } = string.Empty;

    /// <summary>A signed-in client of the administrator; the transport is the host's, under the handler given.</summary>
    public async Task<PrismRagClient> SignedInAsync(Func<HttpMessageHandler, HttpMessageHandler>? wrap = null)
    {
        var transport = Host.CreateHandler();
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = wrap is null ? transport : wrap(transport), MaxRetries = 0 });
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        return client;
    }

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["PrismRag:Host:Roles"] = "ingestion",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(NodesPlugin).Assembly],
            Configure = Script.Configure,
        }, TestContext.Current.CancellationToken);

        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler() });
        await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Integrator" }, cancellationToken: TestContext.Current.CancellationToken);
        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        using (var instance = await client.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken))
        {
            instance.EnsureSuccessStatusCode();
        }

        foreach (var (capability, model) in new[] { ("embedding", ScriptedModelProvider.EmbeddingModel), ("chat", ScriptedModelProvider.ChatModel) })
        {
            using var defaults = await client.Http.PutAsJsonAsync(new Uri($"api/v1/default-models/{capability}", UriKind.Relative), new { model = $"{model}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
            defaults.EnsureSuccessStatusCode();
        }

        var dataset = await client.V1.Datasets.PostAsync(new CreateDatasetRequest { Name = "Handbook" }, cancellationToken: TestContext.Current.CancellationToken);
        Dataset = dataset!.Id!;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}

/// <summary>
/// The convenience layer of the .NET client against the API host (WP-9.4): the upload helper resumes after an
/// interrupted part, the wait helper completes on success and throws with the run's error on failure, and the answer of
/// an assistant and the run of an agent arrive as typed events.
/// </summary>
[Trait("Category", "Component")]
[Collection(ClientDatabaseCollection.Name)]
public sealed class ClientConvenienceTests(IngestingHostFixture fixture) : IClassFixture<IngestingHostFixture>
{
    private const string Text = "Annual leave is twenty-five days.\n\nCarry-over is five days at most.\n\nSick leave needs a note.";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Upload_helper__resumes_after_an_interrupted_part()
    {
        // Part 2's first answer is lost after the deployment stored it, and part 3's first request never arrives.
        var faults = new PartFaults(lostAnswer: 2, neverArrives: 3);
        using var client = await fixture.SignedInAsync(transport => new FaultyParts(faults) { InnerHandler = transport });
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(Text));

        var document = await client.Datasets.UploadAsync(fixture.Dataset, content, "leave.txt", new UploadOptions { PartSize = 32 }, Cancellation);

        document.Name.Should().Be("leave.txt");
        faults.Arrived.Should().Equal([1, 2, 3], "the part whose answer was lost is not sent again, and the one that never arrived is");
        (await DownloadAsync(client, document.Id!)).Should().Be(Text);
    }

    [Fact]
    public async Task Upload_helper__carries_on_with_the_session_of_an_upload_that_stopped()
    {
        var faults = new PartFaults(lostAnswer: null, neverArrives: 2) { Always = true };
        using (var failing = await fixture.SignedInAsync(transport => new FaultyParts(faults) { InnerHandler = transport }))
        {
            using var first = new MemoryStream(Encoding.UTF8.GetBytes(Text));
            var stopped = (await ((Func<Task>)(() => failing.Datasets.UploadAsync(fixture.Dataset, first, "resumed.txt", new UploadOptions { PartSize = 32, MaxAttempts = 2 }, Cancellation)))
                .Should().ThrowAsync<UploadInterruptedException>()).Which;
            stopped.PartNumber.Should().Be(2);
            faults.Arrived.Should().Equal([1]);

            using var client = await fixture.SignedInAsync(transport => new FaultyParts(faults.Heal()) { InnerHandler = transport });
            using var again = new MemoryStream(Encoding.UTF8.GetBytes(Text));
            var document = await client.Datasets.UploadAsync(fixture.Dataset, again, "resumed.txt", new UploadOptions { PartSize = 32, UploadId = stopped.UploadId }, Cancellation);

            faults.Arrived.Should().Equal([1, 2, 3], "part 1 arrived the first time and is not sent again");
            (await DownloadAsync(client, document.Id!)).Should().Be(Text);
        }
    }

    [Fact]
    public async Task Wait_helper__completes_on_succeeded()
    {
        using var client = await fixture.SignedInAsync();
        var path = Path.Combine(Directory.CreateTempSubdirectory("prismrag-client-").FullName, "policy.txt");
        await File.WriteAllTextAsync(path, Text, Cancellation);

        var uploaded = await client.Datasets.UploadFileAsync(fixture.Dataset, path, new UploadOptions { AutoParse = true }, Cancellation);
        var ingested = await client.Documents.WaitForIngestionAsync(fixture.Dataset, uploaded.Id!, new IngestionWaitOptions { PollInterval = TimeSpan.FromMilliseconds(200), Timeout = TimeSpan.FromMinutes(2) }, Cancellation);

        ingested.Status.Should().Be("succeeded");
        ingested.Stats!.Chunks.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Wait_helper__throws_on_failed_with_the_run_error()
    {
        using var client = await fixture.SignedInAsync();

        // No parser of this deployment reads a PDF, so its ingestion fails at parsing.
        using var content = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n"));
        var uploaded = await client.Datasets.UploadAsync(fixture.Dataset, content, "scan.pdf", new UploadOptions { AutoParse = true }, Cancellation);
        var wait = () => client.Documents.WaitForIngestionAsync(fixture.Dataset, uploaded.Id!, new IngestionWaitOptions { PollInterval = TimeSpan.FromMilliseconds(200), Timeout = TimeSpan.FromMinutes(2) }, Cancellation);

        var failed = (await wait.Should().ThrowAsync<IngestionFailedException>()).Which;
        failed.Document!.Status.Should().Be("failed");
        failed.Run.Should().NotBeNull();
        failed.Error.Should().NotBeNullOrWhiteSpace();
        failed.Message.Should().Contain("scan.pdf").And.Contain(failed.Error);
    }

    [Fact]
    public async Task Wait_helper__gives_up_after_its_timeout()
    {
        using var client = await fixture.SignedInAsync();
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(Text));
        var uploaded = await client.Datasets.UploadAsync(fixture.Dataset, content, "unparsed.txt", options: null, Cancellation);

        var wait = () => client.Documents.WaitForIngestionAsync(fixture.Dataset, uploaded.Id!, new IngestionWaitOptions { Timeout = TimeSpan.Zero }, Cancellation);

        (await wait.Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Contain("pending", "a document not asked to be parsed stays pending");
    }

    [Fact]
    public async Task Ask_helper__streams_typed_events()
    {
        fixture.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days.")];
        fixture.Script.AnswerStreaming("Annual leave ", "is twenty-five days.");
        using var client = await fixture.SignedInAsync();
        var assistant = await PostAsync(client, "api/v1/assistants", new { name = "Handbook", datasets = new[] { fixture.Dataset } });

        var events = new List<AssistantEvent>();
        await foreach (var item in client.Assistants.AskAsync(assistant, "How long is annual leave?", Cancellation))
        {
            events.Add(item);
        }

        events[0].Kind.Should().Be(AssistantEventKind.Started);
        events[0].Conversation.Should().NotBeNullOrEmpty();
        events.Should().Contain(item => item.Kind == AssistantEventKind.Retrieval);
        string.Concat(events.Where(item => item.Kind == AssistantEventKind.Content).Select(item => item.Text)).Should().Be("Annual leave is twenty-five days.");
        events[^1].Kind.Should().Be(AssistantEventKind.Completed);
        events[^1].FinishReason.Should().NotBeNullOrEmpty();
        events.Should().NotContain(item => item.Kind == AssistantEventKind.Other, "every event of the contract has its kind");
    }

    [Fact]
    public async Task Run_helper__streams_typed_events()
    {
        using var client = await fixture.SignedInAsync();
        var agent = await PostAsync(client, "api/v1/agents", new { name = $"Greeter {PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid():N}" });
        using (var read = await client.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), Cancellation))
        {
            using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative))
            {
                Content = new StringContent(
                    """{"canvas":{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin","config":{"mode":"conversational"}},{"id":"say","type":"message","config":{"text":"Hello {{sys.query}}"}}],"edges":[{"from":"begin","to":"say"}]}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
            save.Headers.IfMatch.Add(read.Headers.ETag!);
            using var saved = await client.Http.SendAsync(save, Cancellation);
            saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Cancellation));
        }

        await PostAsync(client, $"api/v1/agents/{agent}:publish", new { notes = "first" });

        var events = new List<AgentRunEvent>();
        await foreach (var item in client.Agents.RunAsync(agent, "Hello", Cancellation))
        {
            events.Add(item);
        }

        events[0].Kind.Should().Be(AgentRunEventKind.RunStarted);
        events[0].RunId.Should().NotBeNullOrEmpty();
        events.Should().Contain(item => item.Kind == AgentRunEventKind.NodeCompleted && item.NodeId == "say");
        string.Concat(events.Where(item => item.Kind == AgentRunEventKind.Content).Select(item => item.Text)).Should().Be("Hello Hello");
        events[^1].Kind.Should().Be(AgentRunEventKind.Completed);
        events[^1].IsFinal.Should().BeTrue();
        events.Select(item => item.RunId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public void Typed_events__read_every_name_of_the_contract_and_keep_an_unknown_one()
    {
        AssistantEvent.From(new ServerEvent("7", "content.delta", """{"text":"Hi"}""")).Should().Match<AssistantEvent>(item => item.Kind == AssistantEventKind.Content && item.Text == "Hi" && item.Id == "7");
        AssistantEvent.From(new ServerEvent(null, "error", """{"code":"model.unavailable","detail":"Down."}""")).Should().Match<AssistantEvent>(item => item.Kind == AssistantEventKind.Error && item.Code == "model.unavailable" && item.Detail == "Down.");
        AssistantEvent.From(new ServerEvent(null, "something.new", "not json")).Kind.Should().Be(AssistantEventKind.Other);
        foreach (var name in new[] { "message.started", "retrieval.completed", "progress", "reasoning.delta", "citations", "usage", "message.completed" })
        {
            AssistantEvent.From(new ServerEvent(null, name, "{}")).Kind.Should().NotBe(AssistantEventKind.Other, name);
        }

        var run = AgentRunEvent.From(new ServerEvent("3", "content.delta", """{"run":"run_1","sequence":3,"type":"content.delta","nodeId":"agent","data":{"text":"Hello"}}"""));
        (run.Kind, run.RunId, run.NodeId, run.Text, run.IsFinal).Should().Be((AgentRunEventKind.Content, "run_1", "agent", "Hello", false));
        foreach (var name in new[] { "run.started", "node.started", "node.completed", "node.failed", "reasoning.delta", "tool.started", "tool.completed", "input.requested", "approval.requested", "attachment", "run.suspended", "run.completed", "run.failed", "run.cancelled" })
        {
            AgentRunEvent.From(new ServerEvent(null, name, "{}")).Kind.Should().NotBe(AgentRunEventKind.Other, name);
        }

        AgentRunEvent.From(new ServerEvent(null, "run.failed", "{}")).IsFinal.Should().BeTrue();
        AgentRunEvent.From(new ServerEvent(null, "later.event", "{}")).Kind.Should().Be(AgentRunEventKind.Other);
    }

    /// <summary>Creates a resource over the client's HTTP pipeline and answers its id.</summary>
    private static async Task<string> PostAsync(PrismRagClient client, string path, object body)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue(text);
        using var created = System.Text.Json.JsonDocument.Parse(text);
        return created.RootElement.TryGetProperty("id", out var id) ? id.GetString()! : string.Empty;
    }

    private async Task<string> DownloadAsync(PrismRagClient client, string document)
    {
        using var response = await client.Http.GetAsync(new Uri($"api/v1/datasets/{fixture.Dataset}/documents/{document}/content", UriKind.Relative), Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync(Cancellation);
    }

    /// <summary>Which parts fail on their first try, and the parts that reached the deployment, in order.</summary>
    private sealed class PartFaults(int? lostAnswer, int? neverArrives)
    {
        private readonly HashSet<int> _failedOnce = [];

        public List<int> Arrived { get; } = [];

        /// <summary>Whether the part that never arrives fails on every try, not only the first.</summary>
        public bool Always { get; init; }

        public bool Healed { get; private set; }

        public bool LosesAnswer(int part)
        {
            lock (_failedOnce)
            {
                return !Healed && part == lostAnswer && _failedOnce.Add(part);
            }
        }

        public bool NeverArrives(int part)
        {
            lock (_failedOnce)
            {
                return !Healed && part == neverArrives && (Always || _failedOnce.Add(-part));
            }
        }

        public void Record(int part)
        {
            lock (Arrived)
            {
                Arrived.Add(part);
            }
        }

        /// <summary>No more faults from now on; the record goes on.</summary>
        public PartFaults Heal()
        {
            Healed = true;
            return this;
        }
    }

    /// <summary>Fails the parts of an upload as its faults say, and records the parts that reach the deployment.</summary>
    private sealed class FaultyParts(PartFaults faults) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var marker = path.LastIndexOf("/parts/", StringComparison.Ordinal);
            if (request.Method != HttpMethod.Put || marker < 0)
            {
                return await base.SendAsync(request, cancellationToken);
            }

            var part = int.Parse(path[(marker + "/parts/".Length)..], System.Globalization.CultureInfo.InvariantCulture);
            if (faults.NeverArrives(part))
            {
                throw new HttpRequestException("The connection was reset before the part was sent.");
            }

            var response = await base.SendAsync(request, cancellationToken);
            faults.Record(part);
            if (faults.LosesAnswer(part))
            {
                response.Dispose();
                throw new HttpRequestException("The connection was reset before the answer arrived.");
            }

            return response;
        }
    }
}

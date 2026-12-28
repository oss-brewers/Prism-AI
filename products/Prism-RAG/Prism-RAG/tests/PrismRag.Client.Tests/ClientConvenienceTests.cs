using System.Net;
using System.Text;
using Microsoft.Kiota.Abstractions.Serialization;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Client.Tests;

/// <summary>
/// An API host that ingests with the shipped text parsers and chunkers, embeds and answers through Prism Gateway's scripted
/// connections, and retrieves from scripted knowledge; one administrator, whose tenant has one dataset.
/// </summary>
public sealed class IngestingHostFixture(PostgresFixture server) : IAsyncLifetime
{
    public const string Email = "integrator@example.com";

    private ApiTestHost? _host;

    public ScriptedCompletions Script { get; } = new();

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public string Dataset { get; private set; } = string.Empty;

    /// <summary>A signed-in client of the administrator; the transport is the host's, under the handler given.</summary>
    public Task<PrismRagClient> SignedInAsync(Func<HttpMessageHandler, HttpMessageHandler>? wrap = null)
    {
        var transport = Host.Identities.Handler(Host.Identities[Email], Host.CreateHandler());
        return Task.FromResult(PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = wrap is null ? transport : wrap(transport), MaxRetries = 0 }));
    }

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["Prism:Rag:Host:Roles"] = "ingestion",
                ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],
            Configure = Script.Configure,
        }, TestContext.Current.CancellationToken);

        var user = Host.Identities.Register(Email, platformAdmin: true);
        using var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(user, Host.CreateHandler()) });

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
/// interrupted part, the wait helper completes on success and throws with the run's error on failure, and an answer of
/// <c>POST /rag/v1/answers</c> arrives as its events (C5.2; the assistants and agents whose answers and runs these tests
/// read before left with the carve-out, C3).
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
    public async Task An_answer__streams_as_its_events__from_the_retrieval_to_the_completed_answer()
    {
        using var client = await fixture.SignedInAsync();
        fixture.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days.", "leave.txt")];
        fixture.Script.AnswerStreaming("Annual leave is ", "twenty-five days.");
        var request = new AnswerHttpRequest { Question = "How much annual leave is there?", Datasets = new UntypedArray([new UntypedString(fixture.Dataset)]), Stream = true };

        var events = new List<ServerEvent>();
        await foreach (var item in client.PostEventsAsync("/rag/v1/answers", request, Cancellation))
        {
            events.Add(item);
        }

        var names = events.Select(item => item.Event).ToList();
        names.Should().StartWith("retrieval.completed").And.Contain("content.delta").And.EndWith("answer.completed").And.NotContain("error");
        events[^1].Data.Should().Contain("\"sources\"", "the completed answer names the passages it was given");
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

    private async Task<string> DownloadAsync(PrismRagClient client, string document)
    {
        using var response = await client.Http.GetAsync(new Uri($"rag/v1/datasets/{fixture.Dataset}/documents/{document}/content", UriKind.Relative), Cancellation);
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

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Models;
using PrismRag.Client;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J4 (product document 04) on the context layer: Dana builds answers into her product. Each step goes through a
/// surface a developer uses, against the API host on PostgreSQL with the real ingestion, retrieval and citations; the
/// models are the host's Prism Gateway connections, and only the answer model's text is scripted.
/// <list type="number">
/// <item>She creates an API key scoped to one dataset: it answers from that dataset and reaches no other (RAG-ACC).</item>
/// <item>With that key her product asks <c>POST /rag/v1/answers</c> for a streamed answer: the content arrives as
/// <c>content.delta</c> events without the model's markers, and <c>answer.completed</c> carries the citations and the
/// sources, naming her document (RAG-ANS).</item>
/// <item>With the .NET client <c>PrismRag.Client</c> and a key that may write to the dataset she uploads a document and
/// polls its ingestion to the end; the next answer cites it (RAG-API).</item>
/// <item>She makes a chunker plugin from the SDK's template (<c>dotnet new prismrag-plugin --kind chunker</c>), names its
/// chunker as hers, builds it and runs its tests; she deploys it to the dynamic plugin folder with its hash on the
/// allow-list and restarts the host; the chunker, absent before, is in the catalogue (RAG-EXT).</item>
/// <item>She registers an outbound webhook for <c>document.failed</c>; a document that cannot be parsed fails, and her
/// server receives the event, signed with the subscription's secret.</item>
/// </list>
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ4Tests : IAsyncLifetime
{
    private const string Email = "dana@example.com";

    private readonly PostgresFixture _server = new();
    private const string DanaChunker = "dana.paragraphs";

    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private readonly ReceivingServer _receiver = new();
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("prismrag-j4-");
    private ApiTestHost? _host;
    private TestUser? _dana;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string PluginFolder => Path.Combine(_work.FullName, "plugins");

    public async ValueTask InitializeAsync()
    {
        _script.Features.Add(ModelFeatures.AnswersGenerate);
        await _receiver.StartAsync();
        await _server.InitializeAsync();
        _host = await StartHostAsync(database: null, deployed: null);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
        await _receiver.DisposeAsync();
        try
        {
            _work.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A build server may hold a file of the plugin's build for a moment; the folder is in the temporary directory.
        }
    }

    [Fact]
    public async Task Dana_builds_answers_in__with_a_scoped_key__the_answer_route__the_NET_client__a_chunker_plugin_and_a_webhook()
    {
        var dana = await SignedInAsync(bootstrap: true);
        var dataset = (await OkAsync(dana, HttpMethod.Post, "rag/v1/datasets", new { name = "Product manual" })).GetProperty("id").GetString()!;
        await UploadAsync(dana, dataset, ("warranty.txt", "Warranty. Every kettle is covered by a warranty of two years from the date of purchase."));
        await IngestedAsync(dana, dataset, 1);
        var internalDataset = (await OkAsync(dana, HttpMethod.Post, "rag/v1/datasets", new { name = "Internal" })).GetProperty("id").GetString()!;

        // Step 1: a key scoped to the one dataset. It is shown once; the list names its scope and holds no secret.
        var created = await OkAsync(dana, HttpMethod.Post, "rag/v1/api-keys", new { name = "Storefront", scopes = new[] { "datasets:read" }, resourceScope = new[] { $"dataset:{dataset}" } });
        var key = created.GetProperty("secret").GetString()!;
        var listed = await OkAsync(dana, HttpMethod.Get, "rag/v1/api-keys");
        listed.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Storefront").GetProperty("resourceScope").EnumerateArray().Select(item => item.GetString())
            .Should().Equal($"dataset:{dataset}");
        listed.ToString().Should().NotContain(key[^20..], "the secret is shown once, at creation");
        using var storefront = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host!.Address, ApiKey = key, Transport = _host.CreateHandler(), MaxRetries = 0 });
        var (refused, _) = await SendAsync(storefront, HttpMethod.Post, "rag/v1/answers", new { question = "Hello?", datasets = new[] { internalDataset }, stream = false });
        refused.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.Forbidden], "a key scoped to one dataset reaches no other");
        _script.Reset();

        // Step 2: a streamed answer with the key: the markers held back, the citations and sources at the end.
        _script.AnswerStreaming("Every kettle has a warranty ", "of two years [ID:", "1].");
        var (text, completed) = await StreamAsync(storefront, "How long is the warranty?", dataset);
        text.Should().Be("Every kettle has a warranty of two years.");
        completed.GetProperty("citations").GetArrayLength().Should().Be(1);
        completed.GetProperty("sources").EnumerateArray().Should().ContainSingle(source => source.ToString().Contains("two years", StringComparison.Ordinal) && source.ToString().Contains("warranty.txt", StringComparison.Ordinal), completed.ToString());

        // Step 3: the .NET client uploads a document with a key for the dataset, and polls its ingestion to the end.
        var ingestKey = (await OkAsync(dana, HttpMethod.Post, "rag/v1/api-keys", new { name = "Catalogue sync", scopes = new[] { "datasets:write" }, resourceScope = new[] { $"dataset:{dataset}" } })).GetProperty("secret").GetString()!;
        using (var integration = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, ApiKey = ingestKey, Transport = _host.CreateHandler(), MaxRetries = 0 }))
        {
            using var returns = new MemoryStream(Encoding.UTF8.GetBytes("Returns. An unused kettle may be returned within thirty days for a full refund."));
            var uploaded = await integration.Datasets.UploadAsync(dataset, returns, "returns.txt", new UploadOptions { AutoParse = true }, Cancellation);
            var ingested = await integration.Documents.WaitForIngestionAsync(dataset, uploaded.Id!, new IngestionWaitOptions { PollInterval = TimeSpan.FromMilliseconds(200), Timeout = TimeSpan.FromMinutes(2) }, Cancellation);
            ingested.Status.Should().Be("succeeded");
            ingested.Stats!.Chunks.Should().BeGreaterThan(0);
        }

        _script.AnswerStreaming("Within thirty days [ID:1].");
        var (_, cited) = await StreamAsync(storefront, "Can an unused kettle be returned within thirty days for a full refund?", dataset);
        cited.GetProperty("sources").ToString().Should().Contain("returns.txt", "the document just ingested answers");

        // Step 4: a chunker plugin from the SDK's template, its tests run, deployed; its chunker appears in the catalogue.
        (await ChunkerIdsAsync(dana)).Should().NotContain(DanaChunker);
        var (pluginId, assembly) = await BuildChunkerPluginAsync();
        var folder = Directory.CreateDirectory(Path.Combine(PluginFolder, pluginId)).FullName;
        File.Copy(assembly, Path.Combine(folder, Path.GetFileName(assembly)));
        await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new { id = pluginId, assembly = Path.GetFileName(assembly) }), Cancellation);
        var database = _host.Database;
        await _host.DisposeAsync();
        _host = null;
        _host = await StartHostAsync(database, (pluginId, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(assembly, Cancellation)))));
        dana.Dispose();
        dana = await SignedInAsync(bootstrap: false);
        var plugins = await OkAsync(dana, HttpMethod.Get, "rag/v1/system/info");
        plugins.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain(pluginId);
        (await ChunkerIdsAsync(dana)).Should().Contain(DanaChunker, "a loaded chunker plugin adds its chunker to the catalogue");

        // Step 5: an outbound webhook for failed documents; a document that cannot be parsed fails, and her server hears of it.
        var subscription = await OkAsync(dana, HttpMethod.Post, "rag/v1/webhook-subscriptions", new { name = "Failures", address = new Uri(_receiver.Address, "hooks/prismrag").ToString(), events = new[] { "document.failed" } });
        var secret = subscription.GetProperty("secret").GetString()!;
        string failedId;
        using (var integration = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, ApiKey = ingestKey, Transport = _host.CreateHandler(), MaxRetries = 0 }))
        {
            // No parser of this deployment reads a PDF, so its ingestion fails at parsing.
            using var scan = new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n"));
            var uploaded = await integration.Datasets.UploadAsync(dataset, scan, "scan.pdf", new UploadOptions { AutoParse = true }, Cancellation);
            failedId = uploaded.Id!;
            var wait = () => integration.Documents.WaitForIngestionAsync(dataset, failedId, new IngestionWaitOptions { PollInterval = TimeSpan.FromMilliseconds(200), Timeout = TimeSpan.FromMinutes(2) }, Cancellation);
            await wait.Should().ThrowAsync<IngestionFailedException>();
        }

        await Eventually.BecomesTrueAsync(() => _receiver.Received.Count > 0, "the webhook is delivered", TimeSpan.FromMinutes(1), Cancellation);
        var delivery = _receiver.Received.Should().ContainSingle().Subject;
        delivery.Path.Should().Be("/hooks/prismrag");
        delivery.Headers["X-PrismRag-Event"].Should().Be("document.failed");
        using var payload = JsonDocument.Parse(delivery.Body);
        payload.RootElement.GetProperty("type").GetString().Should().Be("document.failed");
        payload.RootElement.GetProperty("data").GetProperty("documentId").GetString().Should().Be(failedId);
        payload.RootElement.GetProperty("data").GetProperty("datasetId").GetString().Should().Be(dataset);
        payload.RootElement.GetProperty("data").GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
        var signature = delivery.Headers["X-PrismRag-Signature"].Split(',').Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => part[1], StringComparer.Ordinal);
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{signature["t"]}.{delivery.Body}")));
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(signature["v1"]), Encoding.ASCII.GetBytes(expected)).Should().BeTrue("the delivery is signed with the subscription's secret");
        dana.Dispose();
    }

    private async Task<ApiTestHost> StartHostAsync(string? database, (string Id, string Hash)? deployed)
    {
        var settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
        {
            ["Prism:Rag:Host:Roles"] = "ingestion",
            ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
            ["Prism:Rag:Jobs:Queues:webhooks:Concurrency"] = "1",
            ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
            ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
            ["Prism:Rag:Plugins:Load:DynamicDirectory"] = PluginFolder,

            // The receiving server is on this machine, which a deployment's outbound calls may not reach unless allowed.
            ["Prism:Rag:Http:Outbound:AllowPrivateNetworks"] = "true",
            ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
            ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
        };
        if (deployed is { } plugin)
        {
            settings["Prism:Rag:Plugins:Load:Enabled:20"] = plugin.Id;
            settings["Prism:Rag:Plugins:Load:AllowList:0"] = plugin.Hash;
        }

        return await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Database = database,
                Settings = settings,
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],
                Configure = _script.Configure,
            },
            Cancellation);
    }

    private Task<PrismRagClient> SignedInAsync(bool bootstrap)
    {
        // A restarted host keeps the identity provider: Dana signs in to it with the same id and tenant.
        var user = _dana = bootstrap ? _host!.Identities.Register(Email, platformAdmin: true) : _host!.Identities.Adopt(_dana!);
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, Transport = _host.Identities.Handler(user, _host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = user.PersonalTenant;
        return Task.FromResult(client);
    }

    // A streamed answer from the dataset, as Dana's product asks for it: the text of its content events, and the data of
    // its answer.completed event.
    private static async Task<(string Text, JsonElement Completed)> StreamAsync(PrismRagClient client, string question, string dataset)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("rag/v1/answers", UriKind.Relative), new { question, datasets = new[] { dataset }, stream = true }, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/event-stream");
        var events = Events(body);
        events.Should().NotContain(item => item.Name == "error", body);
        var text = string.Concat(events.Where(item => item.Name == "content.delta").Select(item => item.Data.GetProperty("text").GetString()));
        text.Should().NotContain("[ID", "the markers are held back from the content");
        return (events.Single(item => item.Name == "answer.completed").Data.GetProperty("text").GetString()!, events.Single(item => item.Name == "answer.completed").Data);
    }

    private static async Task<IReadOnlyList<string>> ChunkerIdsAsync(PrismRagClient client) =>
        [.. (await OkAsync(client, HttpMethod.Get, "rag/v1/catalog/chunkers")).EnumerateArray().Select(chunker => chunker.GetProperty("id").GetString()!)];

    // The plugin as Dana writes it: the template's chunker project, its chunker named as hers, built against the SDK of
    // this source tree, and its tests run. Answers the plugin's id and its built assembly.
    private async Task<(string Id, string Assembly)> BuildChunkerPluginAsync()
    {
        var root = ComposeFixture.SolutionRoot();
        var hive = Path.Combine(_work.FullName, "hive");
        var output = Path.Combine(_work.FullName, "Dana.Paragraphs");
        var template = Path.Combine(root, "src", "BuildingBlocks", "PrismRag.Plugins.Sdk", "templates", "prismrag-plugin");
        await DotnetSucceedsAsync(_work.FullName, "new", "install", template, "--debug:custom-hive", hive);
        await DotnetSucceedsAsync(_work.FullName, "new", "prismrag-plugin", "--kind", "chunker", "--name", "Dana.Paragraphs", "--output", output, "--sdk-source", root.Replace('\\', '/'), "--debug:custom-hive", hive);

        // Her chunker: the template's, named and described as hers.
        foreach (var file in Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories))
        {
            var code = await File.ReadAllTextAsync(file, Cancellation);
            await File.WriteAllTextAsync(file, code.Replace("\"company.chunker\"", $"\"{DanaChunker}\"", StringComparison.Ordinal), Cancellation);
        }

        var tests = Path.Combine(output, "Dana.Paragraphs.Tests", "Dana.Paragraphs.Tests.csproj");
        await DotnetSucceedsAsync(output, "build", tests, "--nologo", "-v", "q", "-nodeReuse:false", "--disable-build-servers");
        var testAssembly = Directory.EnumerateFiles(Path.Combine(output, "Dana.Paragraphs.Tests", "bin"), "Dana.Paragraphs.Tests.dll", SearchOption.AllDirectories).Single();

        // The template's tests are among them, and every test passes.
        var listed = await DotnetSucceedsAsync(output, "exec", testAssembly, "--list-tests");
        listed.Should().Contain("Manifest__is_valid_and_names_the_plugin");
        await DotnetSucceedsAsync(output, "exec", testAssembly);

        var assembly = Directory.EnumerateFiles(Path.Combine(output, "Dana.Paragraphs", "bin"), "Dana.Paragraphs.dll", SearchOption.AllDirectories).Single();
        var entry = await File.ReadAllTextAsync(Path.Combine(output, "Dana.Paragraphs", "PluginEntry.cs"), Cancellation);
        entry.Should().Contain("PluginId = \"dana.paragraphs\"");
        return ("dana.paragraphs", assembly);
    }

    private static async Task<string> DotnetSucceedsAsync(string folder, params string[] arguments)
    {
        var (exitCode, output) = await DotnetAsync(folder, arguments);
        exitCode.Should().Be(0, $"'dotnet {string.Join(' ', arguments)}' succeeds; it printed:\n{output}");
        return output;
    }
}

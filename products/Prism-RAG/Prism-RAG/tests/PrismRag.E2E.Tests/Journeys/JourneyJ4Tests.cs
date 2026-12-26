using System.ClientModel;
using System.ClientModel.Primitives;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using OpenAI;
using OpenAI.Chat;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.Journeys;

/// <summary>
/// Journey J4 (product document 04): Dana embeds answers in her product. Each step goes through a surface a developer
/// uses, against the API host on PostgreSQL with the real ingestion, retrieval and citations; only the chat model's answers
/// are scripted.
/// <list type="number">
/// <item>She creates an API key scoped to one assistant: it answers as that assistant and finds no other (FR-ID-030).</item>
/// <item>The official OpenAI .NET client, pointed at <c>/openai/v1</c> with <c>model: "assistant/{id}"</c>, streams an answer;
/// asked for them with the extension field <c>reference</c>, the citations arrive in the final chunk's <c>reference</c>
/// (FR-API-010).</item>
/// <item>With the .NET client <c>PrismRag.Client</c> and a key for the dataset she uploads a document and polls its
/// ingestion to the end; the assistant then cites it (FR-API-031, FR-API-006).</item>
/// <item>She makes a tool plugin from the SDK's template (<c>dotnet new prismrag-plugin --kind tool</c>), changes its tool,
/// builds it and runs its conformance kit (TCK-TOOL) as its test project derives it; she deploys it to the dynamic plugin
/// folder with its hash on the allow-list and restarts the host; the tool, absent before, is in the catalogue
/// (FR-EXT-004, FR-TOOL-001).</item>
/// <item>She registers an outbound webhook for <c>document.failed</c>; a document that cannot be parsed fails, and her
/// server receives the event, signed with the subscription's secret (FR-API-040).</item>
/// </list>
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ4Tests : IAsyncLifetime
{
    private const string Email = "dana@example.com";

    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private readonly ReceivingServer _receiver = new();
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("prismrag-j4-");
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private string PluginFolder => Path.Combine(_work.FullName, "plugins");

    public async ValueTask InitializeAsync()
    {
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
    public async Task Dana_embeds_answers__with_a_scoped_key__the_OpenAI_client__the_NET_client__a_tool_plugin_and_a_webhook()
    {
        var dana = await SignedInAsync(bootstrap: true);
        await OkAsync(dana, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey });
        await OkAsync(dana, HttpMethod.Put, "api/v1/default-models/chat", new { model = $"{ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId}" });
        await OkAsync(dana, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        var dataset = (await OkAsync(dana, HttpMethod.Post, "api/v1/datasets", new { name = "Product manual" })).GetProperty("id").GetString()!;
        await UploadAsync(dana, dataset, ("warranty.txt", "Warranty. Every kettle is covered by a warranty of two years from the date of purchase."));
        await IngestedAsync(dana, dataset, 1);
        var assistant = (await OkAsync(dana, HttpMethod.Post, "api/v1/assistants", new { name = "Storefront help", datasets = new[] { dataset } })).GetProperty("id").GetString()!;
        var internalAssistant = (await OkAsync(dana, HttpMethod.Post, "api/v1/assistants", new { name = "Internal" })).GetProperty("id").GetString()!;

        // Step 1: a key scoped to the one assistant. It is shown once; the list names its scope and holds no secret.
        var created = await OkAsync(dana, HttpMethod.Post, "api/v1/api-keys", new { name = "Storefront", scopes = new[] { "chat:use" }, resourceScope = new[] { $"assistant:{assistant}" } });
        var key = created.GetProperty("secret").GetString()!;
        var listed = await OkAsync(dana, HttpMethod.Get, "api/v1/api-keys");
        listed.EnumerateArray().Single(item => item.GetProperty("name").GetString() == "Storefront").GetProperty("resourceScope").EnumerateArray().Select(item => item.GetString())
            .Should().Equal($"assistant:{assistant}");
        listed.ToString().Should().NotContain(key[^20..], "the secret is shown once, at creation");
        _script.Answer("Not for this key.");
        var other = () => OpenAIChat(key, $"assistant/{internalAssistant}").CompleteChatAsync([new UserChatMessage("Hello?")], cancellationToken: Cancellation);
        (await other.Should().ThrowAsync<ClientResultException>()).Which.Status.Should().Be(404, "a key scoped to one assistant finds no other");
        _script.Reset();

        // Step 2: the official OpenAI client streams an answer of the assistant, with its citations in the extension field.
        _script.AnswerStreaming("Every kettle has a warranty ", "of two years [ID:1].");
        var (text, finish, reference) = await StreamAsync(OpenAIChat(key, $"assistant/{assistant}"), "How long is the warranty?");
        text.Should().Be("Every kettle has a warranty of two years [1].");
        finish.Should().Be(ChatFinishReason.Stop);
        reference.ValueKind.Should().Be(JsonValueKind.Object, "the final chunk carries the extension field reference when it is asked for");
        reference.GetProperty("citations").GetArrayLength().Should().Be(1);
        reference.GetProperty("sources").EnumerateArray().Should().ContainSingle(source => source.ToString().Contains("two years", StringComparison.Ordinal) && source.ToString().Contains("warranty.txt", StringComparison.Ordinal), reference.ToString());

        // Step 3: the .NET client uploads a document with a key for the dataset, and polls its ingestion to the end.
        var ingestKey = (await OkAsync(dana, HttpMethod.Post, "api/v1/api-keys", new { name = "Catalogue sync", scopes = new[] { "datasets:write" }, resourceScope = new[] { $"dataset:{dataset}" } })).GetProperty("secret").GetString()!;
        using (var integration = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host!.Address, ApiKey = ingestKey, Transport = _host.CreateHandler(), MaxRetries = 0 }))
        {
            using var returns = new MemoryStream(Encoding.UTF8.GetBytes("Returns. An unused kettle may be returned within thirty days for a full refund."));
            var uploaded = await integration.Datasets.UploadAsync(dataset, returns, "returns.txt", new UploadOptions { AutoParse = true }, Cancellation);
            var ingested = await integration.Documents.WaitForIngestionAsync(dataset, uploaded.Id!, new IngestionWaitOptions { PollInterval = TimeSpan.FromMilliseconds(200), Timeout = TimeSpan.FromMinutes(2) }, Cancellation);
            ingested.Status.Should().Be("succeeded");
            ingested.Stats!.Chunks.Should().BeGreaterThan(0);
        }

        _script.AnswerStreaming("Within thirty days [ID:1].");
        var (_, _, cited) = await StreamAsync(OpenAIChat(key, $"assistant/{assistant}"), "Can an unused kettle be returned within thirty days for a full refund?");
        cited.GetProperty("sources").ToString().Should().Contain("returns.txt", "the document just ingested answers");

        // Step 4: a tool plugin from the SDK's template, its conformance kit run, deployed; its tool appears in the catalogue.
        (await ToolNamesAsync(dana)).Should().NotContain("order_status");
        var (pluginId, assembly) = await BuildToolPluginAsync();
        var folder = Directory.CreateDirectory(Path.Combine(PluginFolder, pluginId)).FullName;
        File.Copy(assembly, Path.Combine(folder, Path.GetFileName(assembly)));
        await File.WriteAllTextAsync(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(new { id = pluginId, assembly = Path.GetFileName(assembly) }), Cancellation);
        var database = _host.Database;
        await _host.DisposeAsync();
        _host = null;
        _host = await StartHostAsync(database, (pluginId, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(assembly, Cancellation)))));
        dana.Dispose();
        dana = await SignedInAsync(bootstrap: false);
        var plugins = await OkAsync(dana, HttpMethod.Get, "api/v1/system/info");
        plugins.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain(pluginId);
        (await ToolNamesAsync(dana)).Should().Contain("order_status", "a loaded tool plugin adds its tools to the catalogue");

        // Step 5: an outbound webhook for failed documents; a document that cannot be parsed fails, and her server hears of it.
        var subscription = await OkAsync(dana, HttpMethod.Post, "api/v1/webhook-subscriptions", new { name = "Failures", address = new Uri(_receiver.Address, "hooks/prismrag").ToString(), events = new[] { "document.failed" } });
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

    private async Task<PrismRagClient> SignedInAsync(bool bootstrap)
    {
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host!.Address, Transport = _host.CreateHandler(), MaxRetries = 0 });
        if (bootstrap)
        {
            await client.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Dana" }, cancellationToken: Cancellation);
        }

        await client.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        return client;
    }

    // The official client, as Dana's product configures it: the deployment's /openai/v1, her key, and the model.
    private ChatClient OpenAIChat(string key, string model) => new(
        model,
        new ApiKeyCredential(key),
        new OpenAIClientOptions
        {
            Endpoint = new Uri(_host!.Address, "openai/v1"),
            Transport = new HttpClientPipelineTransport(_host.App.GetTestClient()),
            RetryPolicy = new ClientRetryPolicy(0),
        });

    // A streamed answer with the extension field `reference` asked for (extra_body in the OpenAI clients): the text, how
    // it finished, and the reference the final chunk carries.
    private static async Task<(string Text, ChatFinishReason? Finish, JsonElement Reference)> StreamAsync(ChatClient client, string question)
    {
        var options = new ChatCompletionOptions();
        options.Patch.Set("$.reference"u8, true);
        var text = new StringBuilder();
        ChatFinishReason? finish = null;
        JsonElement reference = default;
        await foreach (var update in client.CompleteChatStreamingAsync([new UserChatMessage(question)], options, Cancellation))
        {
            foreach (var part in update.ContentUpdate)
            {
                text.Append(part.Text);
            }

            finish = update.FinishReason ?? finish;
            if (update.Patch.Contains("$.reference"u8))
            {
                using var document = JsonDocument.Parse(update.Patch.GetJson("$.reference"u8));
                reference = document.RootElement.Clone();
            }
        }

        return (text.ToString(), finish, reference);
    }

    private static async Task<IReadOnlyList<string>> ToolNamesAsync(PrismRagClient client) =>
        [.. (await OkAsync(client, HttpMethod.Get, "api/v1/catalog/tools")).EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!)];

    // The plugin as Dana writes it: the template's tool project, its tool made hers, built against the SDK of this source
    // tree, and its tests run, the conformance kit among them. Answers the plugin's id and its built assembly.
    private async Task<(string Id, string Assembly)> BuildToolPluginAsync()
    {
        var root = ComposeFixture.SolutionRoot();
        var hive = Path.Combine(_work.FullName, "hive");
        var output = Path.Combine(_work.FullName, "Dana.OrderTools");
        var template = Path.Combine(root, "src", "BuildingBlocks", "PrismRag.Plugins.Sdk", "templates", "prismrag-plugin");
        await DotnetSucceedsAsync(_work.FullName, "new", "install", template, "--debug:custom-hive", hive);
        await DotnetSucceedsAsync(_work.FullName, "new", "prismrag-plugin", "--kind", "tool", "--name", "Dana.OrderTools", "--output", output, "--sdk-source", root.Replace('\\', '/'), "--debug:custom-hive", hive);

        // Her tool: the template's sample, renamed and described as hers, in the plugin and in the kit's calls.
        foreach (var file in Directory.EnumerateFiles(output, "*.cs", SearchOption.AllDirectories))
        {
            var code = await File.ReadAllTextAsync(file, Cancellation);
            await File.WriteAllTextAsync(file, code.Replace("\"echo\"", "\"order_status\"", StringComparison.Ordinal).Replace("Returns the text it is given.", "Says where an order is.", StringComparison.Ordinal), Cancellation);
        }

        var tests = Path.Combine(output, "Dana.OrderTools.Tests", "Dana.OrderTools.Tests.csproj");
        await DotnetSucceedsAsync(output, "build", tests, "--nologo", "-v", "q", "-nodeReuse:false", "--disable-build-servers");
        var testAssembly = Directory.EnumerateFiles(Path.Combine(output, "Dana.OrderTools.Tests", "bin"), "Dana.OrderTools.Tests.dll", SearchOption.AllDirectories).Single();

        // The conformance kit is among the tests, and every test passes.
        var listed = await DotnetSucceedsAsync(output, "exec", testAssembly, "--list-tests");
        listed.Should().Contain("ToolConformance").And.Contain("Valid_calls__return_a_result__that_holds_no_credential_value");
        await DotnetSucceedsAsync(output, "exec", testAssembly);

        var assembly = Directory.EnumerateFiles(Path.Combine(output, "Dana.OrderTools", "bin"), "Dana.OrderTools.dll", SearchOption.AllDirectories).Single();
        var entry = await File.ReadAllTextAsync(Path.Combine(output, "Dana.OrderTools", "PluginEntry.cs"), Cancellation);
        entry.Should().Contain("PluginId = \"dana.ordertools\"");
        return ("dana.ordertools", assembly);
    }

    private static async Task<string> DotnetSucceedsAsync(string folder, params string[] arguments)
    {
        var (exitCode, output) = await DotnetAsync(folder, arguments);
        exitCode.Should().Be(0, $"'dotnet {string.Join(' ', arguments)}' succeeds; it printed:\n{output}");
        return output;
    }
}

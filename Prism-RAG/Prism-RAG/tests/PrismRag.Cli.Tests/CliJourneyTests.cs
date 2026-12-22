using System.Text.Json;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// Journey J4 (product document 04) from the terminal (WP-9.4): an integrator sets a deployment up, creates an API key
/// for her program and signs a second profile in with it; with the key she uploads a document and follows its ingestion,
/// asks an assistant and reads the streamed answer, searches, and runs an agent; she finds the deployment's plugins and
/// state, and every step answers in JSON for her scripts. The host is the API host in process with ingestion, the shipped
/// text parsers and chunkers and node types, the scripted model provider and scripted answers.
/// </summary>
[Trait("Category", "E2E")]
public sealed class CliJourneyTests : IAsyncLifetime
{
    private const string Email = "dana@example.com";

    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new();
    private ApiTestHost? _host;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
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
                Configure = _script.Configure,
            },
            TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
    }

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Journey_J4__from_the_terminal()
    {
        var host = _host!;
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        var folder = Directory.CreateTempSubdirectory("prismrag-journey-");
        try
        {
            // The deployment is set up from the terminal: its administrator, a model provider and the default models.
            Json(await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Dana --password-stdin -o json", ApiTestHost.Password));
            Json(await cli.RunAsync($"auth login --email {Email} --password-stdin -o json", ApiTestHost.Password));
            Json(await cli.RunAsync($"provider instance add {ScriptedModelProvider.ProviderId} --name main --api-key-stdin -o json", ScriptedModelProvider.ValidKey));
            Json(await cli.RunAsync($"provider default set embedding {ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId} -o json"));
            Json(await cli.RunAsync($"provider default set chat {ScriptedModelProvider.ChatModel}@main@{ScriptedModelProvider.ProviderId} -o json"));
            var dataset = Json(await cli.RunAsync("dataset create --name Manuals -o json")).GetProperty("id").GetString()!;
            var assistant = Json(await cli.RunAsync("assistant create --name Support --dataset Manuals -o json")).GetProperty("id").GetString()!;
            Json(await cli.RunAsync("assistant list -o json")).EnumerateArray().Should().ContainSingle(item => item.GetProperty("id").GetString() == assistant);

            // Step 1: an API key for her program, and a second profile signed in with it.
            var key = Json(await cli.RunAsync("key create --name product-integration --scope datasets:write --scope chat:use --scope agents:run -o json"));
            var secret = key.GetProperty("secret").GetString()!;
            Json(await cli.RunAsync($"auth login --profile integration --server {address} --api-key-stdin -o json", secret)).GetProperty("credential").GetString().Should().Be("api key");

            // Step 3: with the key, a document is uploaded and its ingestion followed to its end.
            var manual = Path.Combine(folder.FullName, "warranty.txt");
            await File.WriteAllTextAsync(manual, "The warranty lasts two years from delivery.\n\nReturns are accepted within thirty days.", TestContext.Current.CancellationToken);
            var uploaded = await cli.RunAsync($"document upload Manuals {manual} --wait --timeout 00:01:30 --profile integration -o json");
            Json(uploaded).EnumerateArray().Should().ContainSingle().Which.GetProperty("status").GetString().Should().Be("succeeded");
            uploaded.Error.Should().Contain("warranty.txt: succeeded");
            var document = Json(uploaded)[0].GetProperty("id").GetString()!;
            Json(await cli.RunAsync($"chunk list Manuals {document} --profile integration -o json")).EnumerateArray().Should().NotBeEmpty();

            // Step 2 from the terminal: the assistant answers through the key, streamed, with its citations.
            _script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "The warranty lasts two years from delivery.", "warranty.txt")];
            _script.AnswerStreaming("The warranty lasts ", "two years [ID:1].");
            var asked = Json(await cli.RunAsync($"assistant ask {assistant} How long is the warranty? --profile integration -o json"));
            asked.GetProperty("answer").GetString().Should().StartWith("The warranty lasts two years");
            asked.GetProperty("conversation").GetString().Should().NotBeNullOrEmpty();
            asked.GetProperty("events").EnumerateArray().Select(item => item.GetProperty("event").GetString()).Should().StartWith("message.started").And.EndWith("message.completed");

            _script.AnswerStreaming("Thirty days.");
            var spoken = await cli.RunAsync($"assistant ask Support How long do returns take? --profile integration");
            spoken.ExitCode.Should().Be(0, spoken.Error);
            spoken.Output.Should().Contain("Thirty days.");
            spoken.Error.Should().Contain("--conversation");

            // Retrieval with its scores, as a script reads it.
            Json(await cli.RunAsync("retrieve warranty --dataset Manuals --profile integration -o json")).GetProperty("chunks").GetArrayLength().Should().BeGreaterThan(0);

            // An agent, published and run through the key.
            var agent = Json(await cli.RunAsync("agent create --name Greeter -o json --profile default")).GetProperty("id").GetString()!;
            var export = Path.Combine(folder.FullName, "greeter.json");
            Json(await cli.RunAsync($"agent export Greeter --out {export} -o json --profile default"));
            using (var exported = JsonDocument.Parse(await File.ReadAllTextAsync(export, TestContext.Current.CancellationToken)))
            {
                var canvas = """{"schemaVersion":"1.0","kind":"agent","nodes":[{"id":"begin","type":"begin","config":{"mode":"conversational"}},{"id":"say","type":"message","config":{"text":"Hello {{sys.query}}"}}],"edges":[{"from":"begin","to":"say"}]}""";
                var edited = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["format"] = exported.RootElement.GetProperty("format").GetString(),
                    ["name"] = "Greeter 2",
                    ["description"] = null,
                    ["tags"] = Array.Empty<string>(),
                    ["canvas"] = JsonDocument.Parse(canvas).RootElement,
                    ["resources"] = exported.RootElement.GetProperty("resources"),
                });
                await File.WriteAllTextAsync(export, edited, TestContext.Current.CancellationToken);
            }

            var imported = Json(await cli.RunAsync($"agent import {export} -o json --profile default")).GetProperty("agent").GetProperty("id").GetString()!;
            Json(await cli.RunAsync($"agent publish {imported} --notes first -o json --profile default")).GetProperty("number").GetInt32().Should().Be(1);
            var run = Json(await cli.RunAsync($"agent run {imported} Dana --profile integration -o json"));
            run.GetProperty("answer").GetString().Should().Be("Hello Dana");
            run.GetProperty("status").GetString().Should().Be("run.completed");
            var runs = Json(await cli.RunAsync($"agent runs list {imported} -o json --profile default")).EnumerateArray().ToList();
            runs.Should().ContainSingle().Which.GetProperty("status").GetString().Should().Be("succeeded");
            Json(await cli.RunAsync($"agent runs get {imported} {run.GetProperty("run").GetString()} -o json --profile default")).GetProperty("status").GetString().Should().Be("succeeded");
            Json(await cli.RunAsync($"agent delete {agent} --yes -o json --profile default")).GetProperty("deleted").GetBoolean().Should().BeTrue();

            // Step 4's catalogue and the deployment's state, from the administrator's profile.
            Json(await cli.RunAsync("admin plugins list -o json --profile default")).EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain(["parsing.text", NodesPlugin.PluginId]);
            Json(await cli.RunAsync("admin status -o json --profile default")).GetProperty("status").GetProperty("state").GetString().Should().NotBeNullOrEmpty();
            (await cli.RunAsync("admin users list --profile integration")).ExitCode.Should().Be(1, "an API key without the admin scope does not administer the deployment");
            Json(await cli.RunAsync("admin users list -o json --profile default")).EnumerateArray().Should().ContainSingle(user => user.GetProperty("email").GetString() == Email);

            // The key is revoked, and the program's profile stops working.
            Json(await cli.RunAsync($"key revoke {key.GetProperty("id").GetString()} --yes --profile default -o json"));
            (await cli.RunAsync("dataset list --profile integration")).ExitCode.Should().Be(3);
            Json(await cli.RunAsync($"dataset delete {dataset} --yes --profile default -o json"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

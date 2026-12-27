using System.Text.Json;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// Journey J4 (product document 04) from the terminal (WP-9.4): an integrator sets a deployment up, creates an API key
/// for their program and signs a second profile in with it; with the key they upload a document and follow its ingestion,
/// search, and list the templates a dataset can take (assistants and agents left with the carve-out, C3); they find the
/// deployment's plugins and state, and every step answers in JSON for their scripts. The host is the API host in process with ingestion, the shipped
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
                    ["Prism:Rag:Host:Roles"] = "ingestion",
                    ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly],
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
            // The deployment is set up from the terminal with an administrator's token; Prism Gateway serves the models (C2.3).
            Json(await cli.RunAsync($"auth login --server {address} --token-stdin -o json", host.Identities.Token(host.Identities.Register(Email, platformAdmin: true))));
            var dataset = Json(await cli.RunAsync("dataset create --name Manuals -o json")).GetProperty("id").GetString()!;

            // Step 1: an API key for her program, and a second profile signed in with it.
            var key = Json(await cli.RunAsync("key create --name product-integration --scope datasets:write --scope agents:run -o json"));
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

            // Retrieval with its scores, as a script reads it.
            _script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "The warranty lasts two years from delivery.", "warranty.txt")];
            Json(await cli.RunAsync("retrieve warranty --dataset Manuals --profile integration -o json")).GetProperty("chunks").GetArrayLength().Should().BeGreaterThan(0);

            // The templates a dataset can take, as Prism AI Studio lists them, through the key.
            (await cli.RunAsync("template list --kind ingestion --profile integration")).Output.Should().Contain("builtin/general");

            // Step 4's catalogue and the deployment's state, from the administrator's profile.
            Json(await cli.RunAsync("admin plugins list -o json --profile default")).EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain(["parsing.text"]);
            Json(await cli.RunAsync("admin status -o json --profile default")).GetProperty("status").GetProperty("state").GetString().Should().NotBeNullOrEmpty();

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

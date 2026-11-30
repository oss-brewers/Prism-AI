using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>admin search</c> and <c>dataset reembed</c> (WP-5.13) against the API host on a test server that ingests with the
/// shipped text parser, chunker and analyser: an operation is started and followed to its result, and a store that is
/// not another enabled one is refused with the API's code.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class SearchCommandTests(PostgresFixture server)
{
    private const string Email = "maintainer@example.com";

    [Fact]
    public async Task Rebuild_and_reembed__follow_their_operations_to_the_end__and_a_target_that_is_not_another_store_is_refused()
    {
        await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>
            {
                ["PrismRag:Host:Roles"] = "ingestion",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Plugins:Load:Enabled:3"] = "analysis.standard",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins =
            [
                typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
            ],
        }, TestContext.Current.CancellationToken);
        SearchCommands.PollInterval = TimeSpan.FromMilliseconds(100);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Maintainer --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler() }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
            using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken);
            instance.EnsureSuccessStatusCode();
            using var defaults = await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
            defaults.EnsureSuccessStatusCode();
        }

        (await cli.RunAsync("dataset create --name Handbook")).ExitCode.Should().Be(0);
        var folder = Directory.CreateTempSubdirectory("prismrag-cli-search-");
        try
        {
            var file = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(file, "Annual leave is twenty-five days.", TestContext.Current.CancellationToken);
            (await cli.RunAsync($"document upload Handbook {file} --wait --timeout 00:01:30")).ExitCode.Should().Be(0);

            var rebuilt = await cli.RunAsync("admin search rebuild --wait -o json");

            // The rebuild started the document's run; it is embedded again once that run has ended.
            for (var waited = System.Diagnostics.Stopwatch.StartNew(); ; await Task.Delay(200, TestContext.Current.CancellationToken))
            {
                var listed = await cli.RunAsync("document list Handbook -o json");
                if (!listed.Output.Contains("\"queued\"", StringComparison.Ordinal) && !listed.Output.Contains("\"running\"", StringComparison.Ordinal))
                {
                    break;
                }

                waited.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(1), listed.Output);
            }

            var reembedded = await cli.RunAsync($"dataset reembed Handbook --model {ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId} --wait");
            var started = await cli.RunAsync("admin search rebuild");
            var unknown = await cli.RunAsync("admin search migrate --target nowhere");
            var same = await cli.RunAsync("admin search verify --target memory --wait");

            rebuilt.ExitCode.Should().Be(0, rebuilt.Error);
            using (var result = JsonDocument.Parse(rebuilt.Output))
            {
                result.RootElement.GetProperty("documents").GetInt32().Should().Be(1);
            }

            rebuilt.Error.Should().Contain("100% Started the rebuild of 1 of 1 datasets.");
            reembedded.ExitCode.Should().Be(0, reembedded.Error);
            reembedded.Output.Should().Contain("The re-embedding succeeded.");
            started.ExitCode.Should().Be(0, started.Error);
            started.Output.Should().Contain("started as the operation").And.Contain("--wait");
            unknown.ExitCode.Should().Be(1);
            unknown.Error.Should().Contain("search.unknown_target");
            same.ExitCode.Should().Be(1);
            same.Error.Should().Contain("search.same_store");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

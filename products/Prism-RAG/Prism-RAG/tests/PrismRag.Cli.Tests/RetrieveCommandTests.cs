using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>retrieve</c> (WP-4.4) against the API host on a test server that ingests with the shipped text parser, chunker and
/// analyser: a file is uploaded and parsed, and then found, as JSON and as a table with the trace, and a setting out of
/// its range is refused with the field the API names.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class RetrieveCommandTests(PostgresFixture server)
{
    private const string Email = "searcher@example.com";

    [Fact]
    public async Task Retrieve__finds_an_ingested_chunk__as_json_and_as_a_table_with_the_trace__and_refuses_a_setting_out_of_range()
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
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Searcher --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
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
        var folder = Directory.CreateTempSubdirectory("prismrag-cli-retrieve-");
        try
        {
            var file = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(file, "Annual leave is twenty-five days.\n\nThe canteen opens at eight.", TestContext.Current.CancellationToken);
            var upload = await cli.RunAsync($"document upload Handbook {file} --wait --timeout 00:01:30");
            upload.ExitCode.Should().Be(0, upload.Error);

            var json = await cli.RunAsync("retrieve leave -d Handbook --threshold 0 -o json");
            var table = await cli.RunAsync("retrieve leave -d Handbook --threshold 0 --keyword-weight 1 --candidates 10 --top-n 3 --fusion rrf --offset 0 --trace");
            var refused = await cli.RunAsync("retrieve leave -d Handbook --top-n 20 --candidates 10");
            var nothing = await cli.RunAsync("retrieve zebra -d Handbook --threshold 1");

            json.ExitCode.Should().Be(0, json.Error);
            using (var response = JsonDocument.Parse(json.Output))
            {
                var first = response.RootElement.GetProperty("chunks")[0];
                first.GetProperty("documentName").GetString().Should().Be("leave.txt");
                first.GetProperty("text").GetString().Should().Contain("Annual leave");
            }

            table.ExitCode.Should().Be(0, table.Error);
            table.Output.Should().Contain("Relevance").And.Contain("leave.txt");
            table.Error.Should().Contain("Query: leave").And.Contain("retrieval.recall");
            refused.ExitCode.Should().Be(1);
            refused.Error.Should().Contain("topN").And.Contain("retrieval.invalid");
            nothing.ExitCode.Should().Be(0);
            nothing.Error.Should().Contain("Nothing passed the threshold.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

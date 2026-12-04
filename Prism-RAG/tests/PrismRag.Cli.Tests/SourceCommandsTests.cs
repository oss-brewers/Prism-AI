using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Conformance;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// The source commands (WP-8.5) against the API host with the kit's fake connector: a source added with a key from
/// standard input, tested, linked to a dataset, synced and its log read, a failing test told with its problem, and the
/// source removed.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class SourceCommandsTests(PostgresFixture server)
{
    private const string Email = "sources-operator@example.com";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Add_a_source__test_it__link_a_dataset__sync__read_the_log__and_remove_it()
    {
        var protocol = new FakeSourceProtocol { BatchSize = 2 };
        protocol.Add("cli/doc-1", "content of doc 1");
        protocol.Add("cli/doc-2", "content of doc 2");
        await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?> { ["PrismRag:Jobs:Queues:connectors:Concurrency"] = "1" },
            Configure = builder => builder.Services.AddSingleton<IDataSourceConnector>(provider => new FakeConnector(protocol, provider.GetRequiredService<ISecretStore>())),
        }, TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var address = host.Address.ToString().TrimEnd('/');
        (await cli.RunAsync($"admin bootstrap --server {address} --code {ApiTestHost.BootstrapCode} --email {Email} --display-name Operator --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        (await cli.RunAsync($"auth login --email {Email} --password-stdin", ApiTestHost.Password)).ExitCode.Should().Be(0);
        using (var session = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler() }))
        {
            await session.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
            using var instance = await session.Http.PostAsJsonAsync(new Uri("api/v1/provider-instances", UriKind.Relative), new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey }, TestContext.Current.CancellationToken);
            instance.EnsureSuccessStatusCode();
            using var defaults = await session.Http.PutAsJsonAsync(new Uri("api/v1/default-models/embedding", UriKind.Relative), new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, TestContext.Current.CancellationToken);
            defaults.EnsureSuccessStatusCode();
        }

        Json(await cli.RunAsync("dataset create --name Synced -o json"));
        var added = await cli.RunAsync("source add fake --name Files --setting prefix=cli/ --setting incremental=false --api-key-stdin", "key-of-the-source");
        added.ExitCode.Should().Be(0, added.Error);
        added.Output.Should().Contain("prismrag source test").And.NotContain("key-of-the-source");
        var source = Json(await cli.RunAsync("source list -o json")).EnumerateArray().Single();
        var id = source.GetProperty("id").GetString();
        (source.GetProperty("authMethod").GetString(), source.GetProperty("settings").GetProperty("incremental").GetBoolean()).Should().Be(("api_key", false));

        (await cli.RunAsync($"source test {id}")).Output.Should().Contain("The source answered.");
        protocol.AcceptedToken = "another key";
        var refused = await cli.RunAsync($"source test {id}");
        protocol.AcceptedToken = null;
        refused.ExitCode.Should().Be(1);
        refused.Output.Should().Contain("The source refused the credential");

        var link = Json(await cli.RunAsync($"source link add {id} --dataset Synced --schedule 2h --no-auto-parse -o json"));
        (link.GetProperty("schedule").GetString(), link.GetProperty("autoParse").GetBoolean()).Should().Be(("2h", false));
        var linkId = link.GetProperty("id").GetString();
        var runs = await WaitForRunsAsync(cli, id!, 1);
        runs[0].GetProperty("counters").GetProperty("added").GetInt32().Should().Be(2);

        (await cli.RunAsync($"source link sync {id} {linkId} --action rebuild")).Output.Should().Contain("Asked for a rebuild");
        var logged = await WaitForRunsAsync(cli, id!, 2);
        logged[0].GetProperty("kind").GetString().Should().Be("rebuild");
        (await cli.RunAsync($"source link logs {id} --link {linkId}")).Output.Should().Contain("rebuild").And.Contain("sync");
        (await cli.RunAsync($"source link sync {id} {linkId} --action wrong")).ExitCode.Should().NotBe(0);

        (await cli.RunAsync($"source remove {id}")).ExitCode.Should().Be(2, "no one is at the terminal to confirm");
        (await cli.RunAsync($"source remove {id} --yes")).Output.Should().Contain("Removed the data source");
        Json(await cli.RunAsync("source list -o json")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_setting_not_written_as_name_value__is_refused_before_any_call()
    {
        using var cli = new CliRunner();

        var result = await cli.RunAsync("source add fake --name Files --setting prefix");

        result.ExitCode.Should().NotBe(0);
        (result.Output + result.Error).Should().MatchRegex("(?i)(name=value|sign in|profile)");
    }

    private static async Task<List<JsonElement>> WaitForRunsAsync(CliRunner cli, string source, int finished)
    {
        var until = TimeProvider.System.GetUtcNow().AddMinutes(1);
        while (true)
        {
            var runs = Json(await cli.RunAsync($"source link logs {source} -o json")).EnumerateArray().ToList();
            if (runs.Count >= finished && runs.All(run => run.GetProperty("status").GetString() != "running"))
            {
                return runs;
            }

            TimeProvider.System.GetUtcNow().Should().BeBefore(until, "the runs finish");
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
    }
}

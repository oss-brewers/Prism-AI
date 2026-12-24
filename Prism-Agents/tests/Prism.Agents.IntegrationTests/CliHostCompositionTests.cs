using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Cli;
using Prism.Agents.Security;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-8.5, <c>CliTests</c> (integration tier; design 11, section 10; NFR-SEC-4, STA-16, DX-5): on PostgreSQL, <c>content rekey</c>
/// re-encrypts a tenant's content with the key provider of a host's composition, loaded from the host's assembly; <c>agents list</c> shows a
/// version with a run in flight; <c>trace</c> prints a run's timeline from the stores with no content.</summary>
[Trait("Category", "Integration")]
public sealed class CliHostCompositionTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ThisAssembly => typeof(CliHostCompositionTests).Assembly.Location;

    [Fact]
    public async Task Content_rekey_encrypts_a_tenants_content_with_the_key_provider_of_the_hosts_composition()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using (var stores = PostgresFixture.StoresOver(app, TimeProvider.System))
        {
            await RunAgentAsync(stores, new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped"), wait: true);
        }

        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.runs WHERE encode(output, 'escape') LIKE '%It shipped%'")).Should().Be(1L,
            "the run's output was written in clear, before the host had a key provider");

        var (Code, Out, Err) = await RunAsync("content", "rekey", "--tenant", "default", "--host", ThisAssembly, "--host-type", nameof(KeyedHostComposition), "--connection", app,
            "--allow-insecure-transport", "--no-environment-variables", "--batch-size", "2", "--json");

        Code.Should().Be(PrismAgentsCli.Success, Err);
        var result = JsonNode.Parse(Out)!;
        ((bool?)result["complete"], (string?)result["host"]).Should().Be((true, typeof(CliHostCompositionTests).Assembly.GetName().Name));
        ((long?)result["rewritten"]).Should().BeGreaterThan(0);
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.runs WHERE encode(output, 'escape') LIKE '%It shipped%'")).Should().Be(0L);
        await using var keyed = PostgreSqlStores.Create(app, TimeProvider.System, o => o.AllowInsecureTransport = true, new ContentProtector(null, KeyedHostComposition.Keys));
        var page = await keyed.Runs.ListAsync(new Tenancy.TenantId("default"), new Storage.RunQuery(), Ct);
        page.Items.Should().ContainSingle().Which.Output.Should().Be("It shipped.", "the stores read back with the host's key");
    }

    [Fact]
    public async Task Agents_list_shows_a_version_with_its_run_in_flight_and_trace_prints_a_timeline_without_content()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped").Blocks();
        var (host, handle) = await RunAgentAsync(stores, find, wait: false);
        await using (host)
        {
            for (var i = 0; i < 400 && find.Calls.Count == 0; i++)
            {
                await Task.Delay(25, Ct);
            }

            var (Code, Out, Err) = await RunAsync("agents", "list", "--connection", owner, "--json", "--allow-insecure-transport");
            find.Release();
            await handle!.WaitAsync(Ct);
            var after = await RunAsync("runs", "versions", "--connection", owner, "--allow-insecure-transport");
            var trace = await RunAsync("trace", handle.Id.Value, "--tenant", "default", "--connection", app, "--allow-insecure-transport", "--no-environment-variables");

            Code.Should().Be(PrismAgentsCli.Success, Err);
            var version = JsonNode.Parse(Out)!["versions"]!.AsArray().Should().ContainSingle().Subject!;
            ((string?)version["agent"], (long?)version["runsInFlight"]).Should().Be(("support", 1L));
            after.Out.Should().Contain("No agent version has a run in flight");
            trace.Code.Should().Be(PrismAgentsCli.Success, trace.Err);
            trace.Out.Should().Contain("find_order").And.Contain("Completed").And.NotContain("order 42: shipped").And.NotContain("It shipped");
        }
    }

    private static async Task<(AgentTestHost Host, RunHandle? Handle)> RunAgentAsync(PostgreSqlStores stores, FakeTool tool, bool wait)
    {
        var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("It shipped."))
            .WithTool(tool)
            .WithAgent("support", a => a.WithInstructions("Find orders.").UseModel("scripted/helper").AddTool(tool, ToolRisk.ReadOnly))
            .WithServices(s =>
            {
                s.AddSingleton(stores.Runs);
                s.AddSingleton(stores.Journal);
                s.AddSingleton(stores.Sessions);
                s.AddSingleton(stores.Tenants);
                s.AddSingleton(stores.Audit);
                s.AddSingleton(stores.Files);
                s.AddSingleton(stores.ContextItems);
                s.AddSingleton(stores.AgentVersions);
            })
            .BuildAsync(Ct);
        var request = new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is 42?")] };
        if (!wait)
        {
            return (host, await host.Runner.StartAsync(request, Ct));
        }

        await using (host)
        {
            await host.RunAsync(request, Ct);
        }

        return (host, null);
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var code = await PrismAgentsCli.RunAsync(args, output, error, new Dictionary<string, string?>(), Ct);
        return (code, output.ToString(), error.ToString());
    }
}

/// <summary>A host's composition with a key provider, which <c>content rekey</c> loads from this assembly.</summary>
public sealed class KeyedHostComposition : IPrismAgentsComposition
{
    /// <summary>The host's key provider: one master key for the test run.</summary>
    public static DevelopmentKeyProvider Keys { get; } = DevelopmentKeyProvider.WithRandomKey();

    public void Compose(PrismAgentsBuilder agents, IConfiguration configuration) => agents.UseKeyProvider(Keys);
}

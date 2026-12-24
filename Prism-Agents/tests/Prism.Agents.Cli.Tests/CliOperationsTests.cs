using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Sandbox;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tools;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-8.5, <c>CliTests</c> (design 11, section 10; DX-5, SBX-3, STA-16, NFR-SEC-4): the commands that run with what the host's
/// composition registers (<c>trace</c>, <c>sandbox probe</c>, <c>content rekey</c>), and <c>agents list</c>; each command's output as text and
/// JSON, and its exit codes. The host's composition is given to the tool by a loader of the test's; <see cref="CompositionLoaderTests"/> loads
/// one from an assembly.</summary>
[Trait("Category", "Component")]
public sealed class CliOperationsTests
{
    private const string Owner = "Host=db;Username=owner;Password=owner-secret-1";

    private readonly ICliDatabase _database = Substitute.For<ICliDatabase>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Trace_prints_a_runs_steps_and_tool_calls_and_hides_content_without_the_flag()
    {
        await using var agents = await RunAgentAsync();
        var run = agents.Run.Result.Run.Value;
        var composition = new TestComposition(b => Share(b, agents.Host));

        var (Code, Out, Err) = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll");
        var json = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--json");

        Code.Should().Be(PrismAgentsCli.Success);
        Out.Should().Contain($"Run {run} of the agent support").And.Contain("Completed").And.Contain("Step 0").And.Contain("Step 1")
            .And.Contain("call c1 find_order [ReadOnly, Model]").And.Contain("Content is not shown");
        Out.Should().NotContain("shipped on Monday", "a tool's result is content").And.NotContain("It shipped", "the answer is content").And.NotContain("\"number\"");
        var document = JsonNode.Parse(json.Out)!;
        ((string?)document["agent"], (string?)document["endReason"], (bool?)document["content"], document["steps"]!.AsArray().Count).Should().Be(("support", "Completed", false, 2));
        var call = document["steps"]![0]!["calls"]![0]!;
        ((string?)call["tool"], (string?)call["state"], call["arguments"], call["result"]).Should().Be(("find_order", "Completed", null, null));
        document["output"].Should().BeNull();
        json.Out.Should().NotContain("shipped on Monday");
    }

    [Fact]
    public async Task Trace_prints_content_with_the_flag_only_to_an_operator_granted_it()
    {
        await using var agents = await RunAgentAsync();
        var run = agents.Run.Result.Run.Value;
        var composition = new TestComposition(b =>
        {
            Share(b, agents.Host);
            b.Services.AddSingleton<IPermissionAuthorizer>(new GrantTo("ana"));
        });

        var (Code, Out, Err) = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--content", "--operator", "ana");
        var refused = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--content", "--operator", "bob");
        var unnamed = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--content");
        var fromEnvironment = await RunAsync(new Dictionary<string, string?> { [CliOperator.Variable] = "ana" }, composition,
            "trace", run, "--tenant", "default", "--host", "host.dll", "--content", "--step", "0", "--json");

        Code.Should().Be(PrismAgentsCli.Success);
        Out.Should().Contain("shipped on Monday").And.Contain("Output: It shipped.").And.Contain("\"number\"");
        refused.Code.Should().Be(PrismAgentsCli.Failure);
        refused.Out.Should().Contain("does not grant the operator 'bob' runs.read_content").And.NotContain("shipped on Monday");
        unnamed.Code.Should().Be(PrismAgentsCli.InvalidUsage);
        unnamed.Err.Should().Contain("--operator");
        fromEnvironment.Code.Should().Be(PrismAgentsCli.Success);
        var document = JsonNode.Parse(fromEnvironment.Out)!;
        document["steps"]!.AsArray().Should().ContainSingle();
        ((string?)document["output"]).Should().Be("It shipped.");
        document["steps"]![0]!["calls"]![0]!["result"]!.ToJsonString().Should().Contain("shipped on Monday");
        document["reconstruction"].Should().NotBeNull("with --step and --content, the step's request is rebuilt by WP-8.3's reader");
        var rebuilt = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--content", "--operator", "ana", "--step", "1");
        rebuilt.Out.Should().Contain("Request of step 1, rebuilt").And.Contain("Where is 42?").And.Contain("tools: find_order");
    }

    [Fact]
    public async Task Trace_says_when_a_run_or_a_step_is_not_found_and_refuses_a_bad_command_line()
    {
        await using var agents = await RunAgentAsync();
        var composition = new TestComposition(b => Share(b, agents.Host));
        var run = agents.Run.Result.Run.Value;

        var (Code, Out, Err) = await RunAsync(composition, "trace", run, "--tenant", "acme", "--host", "host.dll");
        var noStep = await RunAsync(composition, "trace", run, "--tenant", "default", "--host", "host.dll", "--step", "9");
        var byOption = await RunAsync(composition, "trace", "--run", run, "--tenant", "default", "--host", "host.dll", "--step", "1");

        Code.Should().Be(PrismAgentsCli.Failure);
        Out.Should().Contain($"The tenant 'acme' has no run '{run}'");
        noStep.Code.Should().Be(PrismAgentsCli.Failure);
        noStep.Out.Should().Contain("no recorded step 9");
        byOption.Code.Should().Be(PrismAgentsCli.Success);
        byOption.Out.Should().Contain("Step 1").And.NotContain("Step 0").And.NotContain("Content is not shown");
        (await RunAsync(composition, "trace", "--tenant", "default")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync(composition, "trace", "not a run!", "--tenant", "default")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync(composition, "trace", run, "--tenant", "default", "stray")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync(composition, "trace", run, "--tenant", "default", "--no-environment-variables")).Err.Should().Contain("trace reads the run from the stores");
        (await RunAsync(composition, "trace", run)).Code.Should().Be(PrismAgentsCli.InvalidUsage);
    }

    [Fact]
    public async Task Agents_list_shows_versions_with_their_hashes_and_runs_in_flight()
    {
        var seen = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero);
        _database.AgentVersionsAsync(Owner, Arg.Any<CancellationToken>()).Returns(
        [
            new AgentVersionInFlight("support", "v1", "aaaaaaaaaaaaaaaaaaaa", seen.AddDays(-9), seen.AddDays(-2), 3),
            new AgentVersionInFlight("support", "v2", "bbbbbbbbbbbbbbbbbbbb", seen.AddDays(-2), seen, 0),
        ]);

        var (Code, Out, Err) = await RunAsync(null, "agents", "list", "--connection", Owner);
        var json = await RunAsync(null, "agents", "list", "--connection", Owner, "--json");
        var inFlight = await RunAsync(null, "agents", "list", "--connection", Owner, "--in-flight", "--json");
        var versions = await RunAsync(null, "runs", "versions", "--connection", Owner);

        Code.Should().Be(PrismAgentsCli.Success);
        Out.Should().Contain("support@v1").And.Contain("aaaaaaaaaaaa").And.Contain("support@v2").And.NotContain(Owner);
        Out.Split('\n').Single(l => l.StartsWith("support@v1", StringComparison.Ordinal)).Should().Contain(" 3 ");
        var all = JsonNode.Parse(json.Out)!["versions"]!.AsArray();
        all.Select(v => ((string?)v!["version"], (long?)v["runsInFlight"])).Should().Equal(("v1", 3L), ("v2", 0L));
        JsonNode.Parse(inFlight.Out)!["versions"]!.AsArray().Select(v => (string?)v!["version"]).Should().Equal("v1");
        versions.Out.Should().Contain("support@v1").And.NotContain("support@v2");
        _database.AgentVersionsAsync(Owner, Arg.Any<CancellationToken>()).Returns([]);
        (await RunAsync(null, "agents", "list", "--connection", Owner)).Out.Should().Contain("seen no agent version");
        (await RunAsync(null, "runs", "versions", "--connection", Owner)).Out.Should().Contain("No agent version has a run in flight");
        (await RunAsync(null, "agents", "list")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
    }

    [Fact]
    public async Task Content_rekey_drives_the_rekey_with_the_hosts_key_provider_and_prints_each_batchs_cursor()
    {
        var batches = new Queue<ContentRekeyBatch>([new(500, 120, "c1"), new(500, 80, "c2"), new(37, 0, null)]);
        var cursors = new List<string?>();
        RekeyBatch rekey = (tenant, cursor, size, ct) =>
        {
            cursors.Add(cursor);
            tenant.Should().Be(new TenantId("acme"));
            size.Should().Be(500);
            return ValueTask.FromResult(batches.Dequeue());
        };
        var composition = new TestComposition(b =>
        {
            b.UseKeyProvider(Substitute.For<IKeyProvider>());
            b.Services.AddSingleton(rekey);
        });

        var (Code, Out, Err) = await RunAsync(composition, "content", "rekey", "--tenant", "acme", "--host", "host.dll");

        Code.Should().Be(PrismAgentsCli.Success);
        Out.Should().Contain("under its current key: 200 value(s) rewritten of 1037 examined, in 3 batch(es)").And.Contain("next cursor c1").And.Contain("next cursor (done)");
        cursors.Should().Equal(null, "c1", "c2");

        batches = new Queue<ContentRekeyBatch>([new(10, 10, "c3"), new(10, 10, "c4")]);
        cursors.Clear();
        var stopped = await RunAsync(composition, "content", "rekey", "--tenant", "acme", "--host", "host.dll", "--cursor", "c2", "--max-batches", "1", "--batch-size", "500", "--json");
        stopped.Code.Should().Be(PrismAgentsCli.Success);
        var document = JsonNode.Parse(stopped.Out)!;
        ((bool?)document["complete"], (string?)document["nextCursor"], (long?)document["rewritten"]).Should().Be((false, "c3", 10L));
        cursors.Should().Equal("c2");
    }

    [Fact]
    public async Task Content_rekey_needs_the_host_a_key_provider_and_the_stores()
    {
        var (Code, Out, Err) = await RunAsync(new TestComposition(_ => { }), "content", "rekey", "--tenant", "acme", "--no-environment-variables");
        var noKey = await RunAsync(new TestComposition(_ => { }), "content", "rekey", "--tenant", "acme", "--host", "host.dll");
        var noStores = await RunAsync(new TestComposition(b => b.UseKeyProvider(Substitute.For<IKeyProvider>())), "content", "rekey", "--tenant", "acme", "--host", "host.dll");
        var fromEnvironment = await RunAsync(new Dictionary<string, string?> { [ComposedServices.HostVariable] = "host.dll" }, new TestComposition(_ => { }),
            "content", "rekey", "--tenant", "acme");

        Code.Should().Be(PrismAgentsCli.InvalidUsage);
        Err.Should().Contain("'--host' is required").And.Contain("key provider");
        noKey.Code.Should().Be(PrismAgentsCli.Failure);
        noKey.Out.Should().Contain("registers no key provider");
        noStores.Code.Should().Be(PrismAgentsCli.Failure);
        noStores.Out.Should().Contain("does not use the PostgreSQL stores");
        fromEnvironment.Out.Should().Contain("registers no key provider", "the host may be named by the environment");
        (await RunAsync(new TestComposition(_ => { }), "content", "rekey", "--tenant", "acme", "--host", "h.dll", "--batch-size", "5000")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync(new TestComposition(_ => { }), "content", "rekey", "--host", "h.dll")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync(new TestComposition(_ => { }), "content", "rekey", "--tenant", "a b", "--host", "h.dll")).Code.Should().Be(PrismAgentsCli.InvalidUsage);
    }

    [Fact]
    public async Task A_composed_container_takes_the_configuration_and_the_connection_and_eval_says_it_is_not_available()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-cli-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """{ "Prism": { "Agents": { "Sandbox": { "MinimumIsolation": "VirtualMachine" } } } }""", Ct);
        try
        {
            var provider = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel, "c") { ProbedIsolation = SandboxIsolation.UserSpaceKernel };
            var composition = new TestComposition(b => b.Services.AddSingleton<ISandboxProvider>(provider));
            var (Code, Out, Err) = await RunAsync(new Dictionary<string, string?> { ["Prism__Agents__Tenancy__Mode"] = "SingleTenant" }, composition,
                "sandbox", "probe", "--host", "h.dll", "--config", path, "--environment", "Development");
            Out.Should().Contain("minimum isolation is VirtualMachine").And.Contain("below the minimum");

            var stores = await RunAsync(new TestComposition(_ => { }), "trace", "01a318ca-2d00-7303-adb5-8fc26fcfcd7a", "--tenant", "acme", "--no-environment-variables",
                "--connection", "Host=127.0.0.1;Port=1;Timeout=2;Username=app;Password=app-secret-9", "--allow-insecure-transport");
            stores.Code.Should().Be(PrismAgentsCli.Failure, "the PostgreSQL stores are composed from --connection, and the database cannot be reached");
            (stores.Out + stores.Err).Should().NotContain("app-secret-9");
        }
        finally
        {
            File.Delete(path);
        }

        var eval = await RunAsync(null, "eval", "--set", "cases.json", "--json");
        eval.Code.Should().Be(PrismAgentsCli.Failure);
        ((bool?)JsonNode.Parse(eval.Out)!["available"]).Should().BeFalse();
    }

    // Runs an agent with one tool call to its end, in a test host whose stores the tool's container then shares.
    private static async Task<AgentRun> RunAgentAsync()
    {
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday");
        var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped."))
            .WithTool(find)
            .WithAgent("support", a => a.WithInstructions("Find orders.").UseModel("scripted/helper").AddTool(find, ToolRisk.ReadOnly))
            .BuildAsync(Ct);
        return new AgentRun(host, await host.RunAsync("support", "Where is 42?", Ct));
    }

    private static void Share(PrismAgentsBuilder builder, AgentTestHost host)
    {
        builder.Services.AddSingleton(host.Services.GetRequiredService<IRunStore>());
        builder.Services.AddSingleton(host.Services.GetRequiredService<IStepJournal>());
        builder.Services.AddSingleton(host.Services.GetRequiredService<ISessionStore>());
        builder.Services.AddSingleton(host.Services.GetRequiredService<IContextItemStore>());
        builder.Services.AddSingleton(host.Services.GetRequiredService<IAgentVersionStore>());
    }

    private Task<(int Code, string Out, string Err)> RunAsync(TestComposition? composition, params string[] args) =>
        RunAsync(new Dictionary<string, string?>(), composition, args);

    private async Task<(int Code, string Out, string Err)> RunAsync(Dictionary<string, string?> environment, TestComposition? composition, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var host = new CliHost(output, error, environment, _time, _database) { Loader = new FixedLoader(composition ?? new TestComposition(_ => { })) };
        var code = await host.RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private sealed record AgentRun(AgentTestHost Host, AgentTestRun Run) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    private sealed class FixedLoader(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }

    private sealed class GrantTo(string subject) : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(caller.FindFirst("sub")?.Value == subject && caller.HasClaim(CliOperator.ToolClaim, "prism-agents-cli"));
    }
}

/// <summary>A host's composition, for the tests: what it registers is the test's.</summary>
public sealed class TestComposition(Action<PrismAgentsBuilder> compose) : IPrismAgentsComposition
{
    public void Compose(PrismAgentsBuilder agents, Microsoft.Extensions.Configuration.IConfiguration configuration) => compose(agents);
}

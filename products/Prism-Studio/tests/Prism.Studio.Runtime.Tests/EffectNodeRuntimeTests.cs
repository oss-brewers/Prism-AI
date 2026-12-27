using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Prism.Agents.Sandbox;
using Prism.Gateway;
using Prism.Gateway.Testing;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Runtime.Flows;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using static Prism.Studio.Runtime.Tests.CompositeFlows;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.5, runtime: a model node's call is in the gateway's ledger under the run's tag and the node's.</summary>
[Trait("Category", "Runtime")]
public sealed class ModelNodeTests
{
    [Fact]
    public async Task The_gateways_ledger_records_the_call_under_the_runs_tag_and_the_nodes()
    {
        await using var models = await GatewayTestHost.Create().WithTenant(Plans.Acme.Value).StartingAt(DateTimeOffset.UtcNow)
            .WithModel("helper", ScriptedResponse.WithText("Paris.")).Grant(Prism.Gateway.Management.GatewayPermissions.UsageRead).BuildAsync();
        var flow = Plan("support--model", [Node("ask", "model", new { model = "scripted/helper", prompt = "Capital of {{sys.query}}?" }), Node("say", "message", new { text = "{{ask.text}}" })],
            [Edge("begin", "ask"), Edge("ask", "say")]);
        await using var rig = await FlowRig.StartAsync([Flows.Artefact(flow)], s => s.AddSingleton(models.Gateway));

        var instance = await rig.StartAsync("support--model", "France", "run_model_1");
        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("Paris.");
        await models.FlushAsync();
        var page = await models.Usage.QueryAsync(GatewayTestHost.Operator, Plans.Acme.Value,
            new Prism.Gateway.Usage.UsageQuery(new Prism.Gateway.Usage.UsageFilter { From = DateTimeOffset.UtcNow.AddHours(-1), To = DateTimeOffset.UtcNow.AddHours(1) }), FlowRig.Ct);
        var record = page.Records.Should().ContainSingle().Subject;
        (record.Feature, record.Tags.RunId, record.Tags.ResourceId, record.Tags.Step).Should().Be(((string, string?, string?, int?))(NodeEffects.ModelFeature, "run_model_1", "ask", 2));
    }

    [Fact]
    public void A_node_names_a_model_a_route_or_a_default()
    {
        GatewayNodeModels.Target(null).Should().Be(new ModelTarget.Default(ModelKind.Chat));
        GatewayNodeModels.Target("default").Should().Be(new ModelTarget.Default(ModelKind.Chat));
        GatewayNodeModels.Target("route:fast").Should().Be(new ModelTarget.Route("fast"));
        GatewayNodeModels.Target("default:embedding").Should().Be(new ModelTarget.Default(ModelKind.Embedding));
        GatewayNodeModels.Target("openai/gpt").Should().Be(ModelTarget.FromModelRef(new ModelRef("openai", "gpt")));
    }
}

/// <summary>T7.5, runtime: an HTTP node sends through the guarded client, carries an idempotency key for a method that is not safe, keeps the
/// credential out of what it writes, and a host outside the workspace's policy is refused at run time.</summary>
[Trait("Category", "Runtime")]
public sealed class HttpNodeTests(StubService stub) : IClassFixture<StubService>
{
    private const string Marker = "s3cr3t-http-node-marker";

    private FlowPlan Post(string path) => Plan("support--http",
        [
            Node("post", "http-request", new { method = "POST", url = new Uri(stub.Address, path).ToString(), body = """{"amount":12}""", credential = "orders" }),
            Node("say", "message", new { text = "{{post.status}} {{post.body.idempotency}} {{post.body.authorization}}" }),
        ],
        [Edge("begin", "post"), Edge("post", "say")]);

    private static Task<FlowRig> RigAsync(FlowPlan flow, IFlowHostPolicy? hosts = null) => FlowRig.StartAsync([Flows.Artefact(flow)], s =>
    {
        s.AddSingleton<Secrets.ISecretReader>(new FixedSecrets(Marker));
        if (hosts is not null)
        {
            s.AddSingleton(hosts);
        }
    }, r => r.ConfigureOutbound(o => o.AllowedHosts.Add("127.0.0.1")));

    [Fact]
    public async Task A_post_carries_the_calls_idempotency_key_and_the_credential_is_in_no_output()
    {
        await using var rig = await RigAsync(Post("/orders/7"));
        var instance = await rig.StartAsync("support--http", "x", "run_http_1");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        var text = FlowRig.Result(ended).GetProperty("text").GetString();
        text.Should().Be("200 run_http_1/post/2/0 Bearer [redacted]");
        ended.ResultJson.Should().NotContain(Marker);
        await using var events = rig.Events.ReadAsync(instance, 0, FlowRig.Ct).GetAsyncEnumerator(FlowRig.Ct);
        while (await events.MoveNextAsync())
        {
            events.Current.PayloadJson.Should().NotContain(Marker, "no event of the run holds the secret");
        }
    }

    [Fact]
    public async Task A_host_the_workspace_does_not_allow_is_refused_at_run_time()
    {
        await using var rig = await RigAsync(Post("/orders/7"), new RefusingHosts());
        var instance = await rig.StartAsync("support--http", "x", "run_http_2");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.DeadStopped);
        ended.TerminalReason.Should().Contain("does not allow requests to 127.0.0.1");
    }

    [Fact]
    public void A_secret_is_redacted_from_a_text_and_a_short_one_is_left()
    {
        GuardedNodeHttp.Redact("you sent abcd1234", "abcd1234").Should().Be("you sent [redacted]");
        GuardedNodeHttp.Redact("abc", "abc").Should().Be("abc");
        GuardedNodeHttp.Redact("text", null).Should().Be("text");
    }

    private sealed class FixedSecrets(string value) : Secrets.ISecretReader
    {
        public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct) => ValueTask.FromResult(value);
    }

    private sealed class RefusingHosts : IFlowHostPolicy
    {
        public ValueTask<bool> AllowsAsync(WorkspaceId workspace, string host, CancellationToken ct) => ValueTask.FromResult(false);
    }
}

/// <summary>T7.5, runtime: a destructive tool in a flow waits for approval under the workspace's deciders; a read-only one runs at once.</summary>
[Trait("Category", "Runtime")]
public sealed class ToolNodeGateTests
{
    private static object Tool(string risk) => new
    {
        tool = new
        {
            @ref = "echo",
            hash = "h",
            source = new { kind = "echo" },
            descriptor = new { name = "delete_order", description = "Deletes an order.", risk, parameterSchema = new { type = "object" } },
        },
        arguments = new { order = "{{sys.query}}" },
    };

    private static FlowPlan Flow(string risk) => Plan("support--tool",
        [Node("act", "tool", Tool(risk)), Node("say", "message", new { text = "{{act.approved}} {{act.result.echo}}" })], [Edge("begin", "act"), Edge("act", "say")]);

    private static Task<FlowRig> RigAsync(string risk) =>
        FlowRig.StartAsync([Flows.Artefact(Flow(risk))], s => s.TryAddEnumerable(ServiceDescriptor.Singleton<IToolSource, EchoSource>()));

    [Fact]
    public async Task A_destructive_tool_waits_for_approval_by_the_deciders_and_runs_once_approved()
    {
        await using var rig = await RigAsync("Destructive");
        var instance = await rig.StartAsync("support--tool", "A-7", "run_tool_1");
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingApproval);
        ApprovalRequest approval;
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            approval = (await rig.Approvals.ListForInstanceAsync(instance, FlowRig.Ct)).Single();
        }

        approval.Assignees.Should().Equal("group:" + AgentPlanBuilderV1.DecidersGroup);
        approval.ExecutorId.Should().Be(ApprovalNodeCompiler.DecisionId("act", "tool"));
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            var decider = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "dana"), new Claim("groups", AgentPlanBuilderV1.DecidersGroup)], "test", "sub", "groups"));
            (await rig.Services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId, new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Approve },
                decider, Plans.Acme.Value, FlowRig.Ct)).Kind.Should().Be(DecisionResultKind.Accepted);
        }

        var ended = await rig.EndedAsync(instance);
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("true A-7");
        EchoSource.Calls.Should().Contain("run_tool_1");
    }

    [Fact]
    public async Task A_read_only_tool_runs_at_once()
    {
        await using var rig = await RigAsync("ReadOnly");
        var instance = await rig.StartAsync("support--tool", "B-8", "run_tool_2");

        var ended = await rig.EndedAsync(instance);

        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        FlowRig.Result(ended).GetProperty("text").GetString().Should().Be("true B-8");
    }

    [Fact]
    public void A_tool_needs_approval_when_its_plan_says_always_or_it_is_destructive()
    {
        ToolNodeExecutor.NeedsApproval(null).Should().BeFalse();
        var plan = ToolNodeExecutor.PlanOf(JsonSerializer.SerializeToElement(Tool("ReadOnly")))!;
        ToolNodeExecutor.NeedsApproval(plan).Should().BeFalse();
        ToolNodeExecutor.NeedsApproval(plan with { Approval = ToolApproval.Always }).Should().BeTrue();
        ToolNodeExecutor.NeedsApproval(plan with { Descriptor = plan.Descriptor with { Risk = "Destructive" } }).Should().BeTrue();
        ToolNodeExecutor.PlanOf(JsonSerializer.SerializeToElement(new { })).Should().BeNull();
    }

    private sealed class EchoSource : IToolSource
    {
        public static List<string> Calls { get; } = [];

        public string Kind => "echo";

        public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object"}""");

        public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
        {
            lock (Calls)
            {
                Calls.Add(activation.Run?.Value ?? string.Empty);
            }

            return ValueTask.FromResult<AIFunction>(AIFunctionFactory.Create((string order) => JsonSerializer.SerializeToElement(new { echo = order }), tool.Descriptor.Name));
        }

        public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => ValueTask.FromResult(new ToolTestResult(true, "ok"));
    }
}

/// <summary>T7.5: code runs in a sandbox of Prism-Agents of its own, at the plan's isolation, without a network; a program that fails is the node's
/// failure; no sandbox, no node.</summary>
[Trait("Category", "Unit")]
public sealed class CodeNodeTests
{
    private static readonly NodeCall Call = new(null, Plans.Acme, "calc", 2, "run_c/calc/2/0");

    [Fact]
    public async Task Code_runs_in_the_fake_sandbox_with_the_plans_limits()
    {
        var sandbox = Substitute.For<ISandbox>();
        sandbox.ExecuteAsync(Arg.Any<SandboxRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SandboxExecution(0, "printed", string.Empty, JsonElement.Parse("42"), TimeSpan.FromSeconds(1), false, false));
        var provider = Substitute.For<ISandboxProvider>();
        provider.AcquireAsync(Arg.Any<SandboxSpec>(), Arg.Any<CancellationToken>()).Returns(sandbox);
        var nodes = new AgentsNodeSandbox(new ServiceCollection().AddSingleton(provider).BuildServiceProvider(), TimeProvider.System);

        var answer = await nodes.RunAsync(Call, new CodeCall("python", "def main(x): return x", JsonElement.Parse("""{"x":42}"""), JsonElement.Parse("""{"isolation":"VirtualMachine"}"""),
            TimeSpan.FromSeconds(9)), CancellationToken.None);

        answer.Result.GetInt32().Should().Be(42);
        answer.Output.Should().Be("printed");
        await provider.Received(1).AcquireAsync(Arg.Is<SandboxSpec>(s => s.MinimumIsolation == SandboxIsolation.VirtualMachine && s.Limits.WallClock == TimeSpan.FromSeconds(9)
            && s.Network == SandboxNetwork.None && s.Tenant.Value == "acme"), Arg.Any<CancellationToken>());
        await sandbox.Received(1).ExecuteAsync(Arg.Is<SandboxRequest>(r => r.Inputs["x"].GetInt32() == 42 && r.TimeLimit == TimeSpan.FromSeconds(9)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_program_that_fails_is_the_nodes_failure_and_without_a_sandbox_there_is_no_node()
    {
        var sandbox = Substitute.For<ISandbox>();
        sandbox.ExecuteAsync(Arg.Any<SandboxRequest>(), Arg.Any<CancellationToken>())
            .Returns(new SandboxExecution(1, string.Empty, "boom", null, TimeSpan.FromSeconds(1), false, false));
        var provider = Substitute.For<ISandboxProvider>();
        provider.AcquireAsync(Arg.Any<SandboxSpec>(), Arg.Any<CancellationToken>()).Returns(sandbox);
        var code = new CodeCall("python", "x", JsonElement.Parse("{}"), null, TimeSpan.FromSeconds(1));

        await FluentActions.Awaiting(() => new AgentsNodeSandbox(new ServiceCollection().AddSingleton(provider).BuildServiceProvider(), TimeProvider.System).RunAsync(Call, code, CancellationToken.None).AsTask())
            .Should().ThrowAsync<NodeFailedException>().Where(e => e.Code == AgentsNodeSandbox.FailedCode && e.Message.Contains("boom"));
        await FluentActions.Awaiting(() => new AgentsNodeSandbox(new ServiceCollection().BuildServiceProvider(), TimeProvider.System).RunAsync(Call, code, CancellationToken.None).AsTask())
            .Should().ThrowAsync<NodeFailedException>().Where(e => e.Code == NodeCodes.Unavailable);
    }
}

/// <summary>T7.5: the node pack's effect ledger over Studio's, and the stores in memory.</summary>
[Trait("Category", "Unit")]
public sealed class EffectLedgerTests
{
    [Fact]
    public async Task An_effect_is_begun_once_and_found_completed()
    {
        var ledger = new InMemoryRunEffectLedger();
        var adapter = new RunEffectLedgerAdapter(ledger);
        var run = new RunActivationContext(new RunId("run_l"), Plans.Acme, EnvironmentVariables.Empty);

        (await adapter.BeginAsync(run, "k", CancellationToken.None)).Should().BeTrue();
        (await adapter.BeginAsync(run, "k", CancellationToken.None)).Should().BeFalse();
        (await ledger.FindAsync(Plans.Acme, run.Run, "k", CancellationToken.None)).Should().Be(Prism.Studio.Effects.EffectState.Begun);
        await adapter.CompleteAsync(run, "k", CancellationToken.None);
        (await ledger.FindAsync(Plans.Acme, run.Run, "k", CancellationToken.None)).Should().Be(Prism.Studio.Effects.EffectState.Completed);
        (await ledger.FindAsync(Plans.Acme, run.Run, "other", CancellationToken.None)).Should().BeNull();

        var blobs = new InMemoryRunBlobStore();
        await blobs.PutAsync(Plans.Acme, "f", new byte[] { 1, 2 }, "application/octet-stream", CancellationToken.None);
        (await blobs.ReadAsync(Plans.Acme, "f", CancellationToken.None)).Should().Equal(1, 2);
        (await blobs.ReadAsync(Plans.Acme, "none", CancellationToken.None)).Should().BeNull();
        blobs.Count.Should().Be(1);
        (await new AnyHostPolicy().AllowsAsync(Plans.Acme, "x.example", CancellationToken.None)).Should().BeTrue();
    }
}

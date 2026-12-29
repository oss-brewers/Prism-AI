using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using static Prism.Studio.Runtime.Tests.CompositeFlows;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Studio.Runtime.Tests;

/// <summary>T7.5, runtime: a tool node's result is the tool's value as JSON, whatever the tool returns; a tool that fails, a source this runtime does
/// not have and a node without a tool dead-stop the run; a rejected approval writes approved false and calls nothing; the credential is read by name
/// at the call.</summary>
[Trait("Category", "Runtime")]
public sealed class ToolNodeCoverageTests
{
    private static object Tool(string shape, string risk = "ReadOnly", string source = "shapes", object? arguments = null) => new
    {
        tool = new
        {
            @ref = "shapes",
            hash = "h",
            source = new { kind = source },
            descriptor = new { name = "shape_tool", description = "Returns a value of a shape.", risk, parameterSchema = new { type = "object" } },
        },
        arguments = arguments ?? new { shape },
    };

    private static FlowPlan Flow(object config) => Plan("support--shapes",
        [Node("act", "tool", config), Node("say", "message", new { text = "{{act.approved}}|{{act.result}}" })], [Edge("begin", "act"), Edge("act", "say")]);

    private static async Task<WorkflowInstance> RunAsync(object config, string key)
    {
        await using var rig = await RigAsync(config);
        var instance = await rig.StartAsync("support--shapes", "q", key);
        return await rig.EndedAsync(instance);
    }

    private static Task<FlowRig> RigAsync(object config) => FlowRig.StartAsync([Flows.Artefact(Flow(config))], s =>
    {
        s.TryAddEnumerable(ServiceDescriptor.Singleton<IToolSource, ShapesSource>());
        s.AddSingleton<Secrets.ISecretReader>(new NamedSecrets());
    });

    private static string Said(WorkflowInstance ended)
    {
        ended.Status.Should().Be(InstanceStatus.Completed, ended.TerminalReason);
        // A message renders a JSON value as the template engine prints it; the comparison is of its content.
        return string.Concat(FlowRig.Result(ended).GetProperty("text").GetString()!.Where(c => !char.IsWhiteSpace(c)));
    }

    [Theory]
    [InlineData("json-text", "true|{\"n\"=>1}")]
    [InlineData("plain-text", "true|plainwords")]
    [InlineData("nothing", "true|")]
    [InlineData("element", "true|12")]
    [InlineData("object", "true|{\"name\"=>\"box\",\"size\"=>3}")]
    [InlineData("secret", "true|value-of-orders")]
    public async Task The_result_is_the_tools_value_as_json(string shape, string said) =>
        Said(await RunAsync(Tool(shape), "run_shape_" + shape)).Should().Be(said);

    [Fact]
    public async Task Arguments_that_are_not_an_object_are_none() =>
        Said(await RunAsync(Tool("unused", arguments: "plain"), "run_shape_args")).Should().Be("true|noarguments");

    [Theory]
    [InlineData("throws", "shapes", "The tool shape_tool failed: The tool broke.")]
    [InlineData("anything", "none-such", "has no tool source 'none-such'")]
    public async Task A_tool_that_fails_and_a_source_this_runtime_does_not_have_dead_stop_the_run(string shape, string source, string reason)
    {
        var ended = await RunAsync(Tool(shape, source: source), "run_shape_fail_" + source);

        ended.Status.Should().Be(InstanceStatus.DeadStopped);
        ended.TerminalReason.Should().Contain(reason);
    }

    [Fact]
    public async Task A_node_without_a_tool_dead_stops_the_run()
    {
        var ended = await RunAsync(new { arguments = new { } }, "run_shape_none");

        ended.Status.Should().Be(InstanceStatus.DeadStopped);
    }

    [Fact]
    public async Task A_rejected_approval_writes_approved_false_and_calls_nothing()
    {
        await using var rig = await RigAsync(Tool("throws", "Destructive", arguments: new { }));
        var instance = await rig.StartAsync("support--shapes", "q", "run_shape_reject");
        await rig.UntilAsync(instance, i => i.Status == InstanceStatus.AwaitingApproval);
        using (TenantScope.Begin(Plans.Acme.Value))
        {
            var approval = (await rig.Approvals.ListForInstanceAsync(instance, FlowRig.Ct)).Single();
            var decider = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "dana"), new Claim("groups", AgentPlanBuilderV1.DecidersGroup)], "test", "sub", "groups"));
            (await rig.Services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId,
                new ApprovalDecisionInput { Decision = ApprovalOutcomeKind.Reject, Comment = "Not today." }, decider, Plans.Acme.Value, FlowRig.Ct)).Kind.Should().Be(DecisionResultKind.Accepted);
        }

        Said(await rig.EndedAsync(instance)).Should().Be("false|");
    }

    private sealed class NamedSecrets : Secrets.ISecretReader
    {
        public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct) => ValueTask.FromResult("value-of-" + name);
    }

    private sealed class ShapesSource : IToolSource
    {
        public string Kind => "shapes";

        public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{"type":"object"}""");

        public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => ValueTask.FromResult<AIFunction>(new Shapes(activation));

        public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) => ValueTask.FromResult(new ToolTestResult(true, "ok"));
    }

    // A function that returns its value as it is, not as JSON, so that the node sees each kind of value a tool can give.
    private sealed class Shapes(ToolActivation activation) : AIFunction
    {
        public override string Name => "shape_tool";

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            if (!arguments.TryGetValue("shape", out var given) || given is not JsonElement { ValueKind: JsonValueKind.String } shape)
            {
                return "no arguments";
            }

            return shape.GetString() switch
            {
                "json-text" => """{"n":1}""",
                "plain-text" => "plain words",
                "nothing" => null,
                "element" => JsonElement.Parse("[1,2]"),
                "object" => new Box("box", 3),
                "secret" => await activation.ReadCredential!("orders", cancellationToken),
                _ => throw new InvalidOperationException("The tool broke."),
            };
        }
    }

    private sealed record Box(string Name, int Size);
}

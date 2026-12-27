using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Prism.Studio.Plans;
using Prism.Workflows.Abstractions;

namespace Prism.Studio.Runtime.Flows;

/// <summary>
/// The tool node (T7.5; L05, sections 6 and 7): the tool the publication inlined, made by its source in <see cref="Tools.ToolSourceRegistry"/>
/// with the run's activation (the credential read by name at the call), and called once with the node's <c>arguments</c>. A tool the plan marks
/// <c>always</c>, or a destructive one, waits first for approval by the workspace's deciders, as an agent's tool does, through a gate of Prism AI
/// Workflow: its proposal names the tool and its arguments. A rejection gives <c>approved</c> false and no result. The node writes
/// <c>result</c> and <c>approved</c>. A read-only tool is called again after a recovery; any other that may have run fails with
/// <c>node.effect_uncertain</c>.
/// </summary>
public sealed class ToolNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "tool";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new ToolNodeExecutor(executorId, node, services);
}

/// <summary>The executor of a tool node: see <see cref="ToolNodeFactory"/>.</summary>
public sealed class ToolNodeExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
{
    /// <summary>The code of a tool whose source this runtime does not have.</summary>
    public const string UnknownSourceCode = "tool.unknown_source";

    /// <summary>The code of a tool that failed.</summary>
    public const string FailedCode = "tool.failed";

    private readonly IServiceProvider _services = services;

    /// <summary>The tool plan a node's configuration inlines.</summary>
    public static ToolPlan? PlanOf(JsonElement config) =>
        config.ValueKind == JsonValueKind.Object && config.TryGetProperty("tool", out var tool) && tool.ValueKind == JsonValueKind.Object
            ? tool.Deserialize<ToolPlan>(PlanJson.Options)
            : null;

    /// <summary>Whether a tool waits for approval before it runs: the plan marks it <c>always</c>, or it is destructive.</summary>
    public static bool NeedsApproval(ToolPlan? plan) =>
        plan is not null && (plan.Approval == ToolApproval.Always || string.Equals(plan.Descriptor.Risk, "Destructive", StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var plan = PlanOf(execution.Inputs) ?? throw new NodeFailedException(RunLimits.InputFailedCode, $"The node '{NodeId}' names no tool.");
        if (NeedsApproval(plan))
        {
            var arguments = execution.Inputs.TryGetProperty("arguments", out var given) ? given.GetRawText() : "{}";
            return await execution.AwaitReplyAsync(new ApprovalProposal($"Run the tool {plan.Descriptor.Name}?", arguments), ApprovalNodeCompiler.DecisionId(NodeId, ToolNodeFactory.TypeIdValue), cancellationToken);
        }

        return await CallAsync(execution, plan, cancellationToken);
    }

    /// <inheritdoc />
    protected override async ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
    {
        var verdict = reply.Deserialize<ApprovalVerdict>(JsonSerializerOptions.Web);
        if (verdict?.Decision != "approved")
        {
            return NodeResult.WithOutputs(new Dictionary<string, object?>(StringComparer.Ordinal) { ["approved"] = false, ["result"] = null, ["decidedBy"] = verdict?.DecidedBy });
        }

        var plan = PlanOf(execution.Inputs) ?? throw new NodeFailedException(RunLimits.InputFailedCode, $"The node '{NodeId}' names no tool.");
        return await CallAsync(execution, plan, cancellationToken);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder)
            .ConfigureRoutes(routes => routes.AddHandler<ApprovalVerdict>((verdict, context, ct) => ResumeWithAsync(JsonSerializer.SerializeToElement(verdict, JsonSerializerOptions.Web), context, ct)))
            .SendsMessage<ApprovalProposal>();

    private async ValueTask<NodeResult> CallAsync(NodeExecution execution, ToolPlan plan, CancellationToken cancellationToken)
    {
        var registry = _services.GetService<Tools.ToolSourceRegistry>() ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host has no tool sources.");
        var source = registry.For(plan.Source.Kind) ?? throw new NodeFailedException(UnknownSourceCode, $"This runtime has no tool source '{plan.Source.Kind}'.");
        var run = execution.Run;
        var workspace = run?.Workspace ?? throw new NodeFailedException(NodeCodes.Unavailable, "A tool node runs in a run.");
        var secrets = _services.GetService<Secrets.ISecretReader>();
        var activation = new ToolActivation(workspace, _services)
        {
            Run = run.Run,
            ReadCredential = secrets is null ? null : (name, token) => secrets.ReadAsync(workspace, name, token),
        };
        var arguments = execution.Inputs.TryGetProperty("arguments", out var given) && given.ValueKind == JsonValueKind.Object
            ? new AIFunctionArguments(given.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone(), StringComparer.Ordinal))
            : new AIFunctionArguments();
        await NodeEffects.BeginAsync(execution, NodeId, 0, repeatable: string.Equals(plan.Descriptor.Risk, "ReadOnly", StringComparison.OrdinalIgnoreCase), cancellationToken);
        object? result;
        try
        {
            var function = await source.CreateAsync(plan, activation, cancellationToken);
            result = await function.InvokeAsync(arguments, cancellationToken);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or NodeFailedException or TransientPortException))
        {
            throw new NodeFailedException(FailedCode, $"The tool {plan.Descriptor.Name} failed: {exception.Message}");
        }

        await execution.CompleteEffectAsync(0, cancellationToken);
        var value = result switch
        {
            null => JsonSerializer.SerializeToElement<object?>(null),
            JsonElement json => json,
            string text => Parse(text),
            _ => JsonSerializer.SerializeToElement(result, result.GetType(), JsonSerializerOptions.Web),
        };
        return NodeResult.WithOutputs(new Dictionary<string, object?>(StringComparer.Ordinal) { ["approved"] = true, ["result"] = value });
    }

    private static JsonElement Parse(string text)
    {
        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text);
        }
    }
}

/// <summary>Compiles a tool node (T7.5): a tool that needs approval gets a decision executor, <c>tool:&lt;node&gt;:decision</c>, behind a locked gate
/// assigned to the workspace's deciders; any other is the node's executor alone.</summary>
public sealed class ToolNodeCompiler : IContainerNodeCompiler
{
    /// <inheritdoc />
    public string TypeId => ToolNodeFactory.TypeIdValue;

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var plan = ToolNodeExecutor.PlanOf(compilation.Node.Config);
        if (!ToolNodeExecutor.NeedsApproval(plan))
        {
            return new ContainerBinding(compilation.Executor, compilation.Executor);
        }

        var decision = new ApprovalDecisionExecutor(ApprovalNodeCompiler.DecisionId(compilation.Node.Id, ToolNodeFactory.TypeIdValue), compilation.Executor.Id);
        var binding = compilation.Attacher is HostAttacher host
            ? host.Context.Node(decision, gate => gate.Mode(ExecutionMode.RequireApproval)
                .Reason($"The tool {plan!.Descriptor.Name} is {plan.Descriptor.Risk} and needs approval before it runs.")
                .AssignTo("group:" + AgentPlanBuilderV1.DecidersGroup)
                .OnRejection(RejectionAction.ReturnToNode)
                .OnExpiry(ExpiryAction.DeadStop)
                .Locked())
            : compilation.Attach(decision);
        compilation.Builder.BindExecutor(binding);
        compilation.Builder.AddEdge<ApprovalProposal>(compilation.Executor, binding, proposal => proposal is not null);
        compilation.Builder.AddEdge<ApprovalVerdict>(binding, compilation.Executor, verdict => verdict is not null);
        return new ContainerBinding(compilation.Executor, compilation.Executor);
    }
}

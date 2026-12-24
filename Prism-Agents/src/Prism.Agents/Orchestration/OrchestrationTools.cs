using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Orchestration;

/// <summary>The tools of an agent's delegates and handoffs (design 04, sections 10.2 and 10.3): each is a tool of the agent's definition like
/// any other, so that a call passes screening, approval, limits, execution and the audit trail through the tool pipeline (plan 07, WP-7.2 and
/// WP-7.3). <c>delegate_to_&lt;agent&gt;</c> takes the task; <c>handoff_to_&lt;agent&gt;</c> takes an optional reason.</summary>
internal static class OrchestrationTools
{
    /// <summary>The prefix of a handoff tool's name.</summary>
    public const string HandoffPrefix = "handoff_to_";

    /// <summary>The time limit of a delegation call: the child is bounded by its own limits and by its parent's active time, so the tool's own
    /// limit only keeps a call from being held for ever.</summary>
    public static readonly TimeSpan DelegationTimeout = TimeSpan.FromHours(24);

    /// <summary>The name of the tool that hands the conversation to an agent.</summary>
    /// <param name="agent">The agent.</param>
    /// <returns><c>handoff_to_&lt;agent&gt;</c>.</returns>
    public static string HandoffTool(string agent) => HandoffPrefix + agent;

    /// <summary>The bindings of the delegation tool of each delegate and the handoff tool of each target, in that order.</summary>
    /// <param name="delegates">The agent's delegates.</param>
    /// <param name="handoffs">The agents it may hand off to.</param>
    /// <returns>The bindings.</returns>
    public static IEnumerable<ToolBinding> Bindings(IReadOnlyList<DelegateBinding> delegates, IReadOnlyList<string> handoffs)
    {
        foreach (var binding in delegates)
        {
            yield return Delegate(binding, binding.Risk ?? ToolRisk.Destructive);
        }

        foreach (var target in handoffs)
        {
            yield return Handoff(target, null);
        }
    }

    /// <summary>The binding of a delegation tool, with its risk class.</summary>
    /// <param name="binding">The delegate.</param>
    /// <param name="risk">The tool's risk class.</param>
    /// <returns>The binding.</returns>
    public static ToolBinding Delegate(DelegateBinding binding, ToolRisk risk)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var descriptor = new ToolDescriptor
        {
            Name = binding.ToolName,
            Description = binding.Description,
            ParameterSchema = OrchestrationToolsSchemas.Delegate,
            Risk = risk,
            Timeout = DelegationTimeout,
            ErrorsEndRun = binding.FailureEndsRun,
        };
        return new(new DelegateFunction(binding), binding.MaxResultBytes is { } max ? descriptor with { MaxResultBytes = max } : descriptor);
    }

    /// <summary>The binding of a handoff tool.</summary>
    /// <param name="target">The agent the conversation is handed to.</param>
    /// <param name="about">What the target does, from its definition, where the catalogue knows it.</param>
    /// <returns>The binding.</returns>
    public static ToolBinding Handoff(string target, string? about)
    {
        var description = string.Create(CultureInfo.InvariantCulture,
            $"Hands the conversation over to the agent '{target}', which continues it from the next step with its own instructions and tools.{(string.IsNullOrWhiteSpace(about) ? string.Empty : " It " + about.Trim())}");
        return new(new HandoffFunction(target, description), new ToolDescriptor
        {
            Name = HandoffTool(target),
            Description = description,
            ParameterSchema = OrchestrationToolsSchemas.Handoff,
            Risk = ToolRisk.ReadOnly,
        });
    }

    /// <summary>The agent a handoff tool of an agent hands to, or null for a tool that is not one of its handoffs.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>The target.</returns>
    public static string? HandoffTarget(AgentDefinition agent, string tool)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (tool is null || !tool.StartsWith(HandoffPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var target = tool[HandoffPrefix.Length..];
        return agent.Handoffs.Contains(target, StringComparer.Ordinal) ? target : null;
    }

    /// <summary>The handoff a step made, read from its journal: the last call of one of the agent's handoff tools that completed. A step entered
    /// again after a stop finds it as a step that ran it does, so the step's commit sets the active agent either way (design 04, section 10.3).</summary>
    /// <param name="step">The step, with its calls.</param>
    /// <param name="agent">The agent that held the conversation in the step.</param>
    /// <returns>The target, the call and the model's reason; null when the step made no handoff.</returns>
    public static (string Target, string CallId, string? Reason)? HandoffOf(StepRecord step, AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(agent);
        if (agent.Handoffs.Count == 0)
        {
            return null;
        }

        foreach (var call in step.Calls.OrderByDescending(c => c.Ordinal))
        {
            if (call.State == ToolCallState.Completed && call.ErrorCode is null && HandoffTarget(agent, call.Tool) is { } target)
            {
                var arguments = call.EffectiveArguments ?? call.Arguments;
                var reason = arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                return (target, call.CallId, reason);
            }
        }

        return null;
    }

    /// <summary>The text of an argument, as the function-invoking client or the pipeline gives it.</summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="name">The argument.</param>
    /// <returns>The text, or null.</returns>
    public static string? Text(AIFunctionArguments arguments, string name)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.TryGetValue(name, out var value)
            ? value switch
            {
                null => null,
                string text => text,
                JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
                JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
                JsonElement element => element.GetRawText(),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture),
            }
            : null;
    }

    /// <summary>The context the tool pipeline bound into a call; a call made outside the pipeline is refused.</summary>
    /// <param name="arguments">The call's arguments.</param>
    /// <param name="tool">The tool.</param>
    /// <returns>The context.</returns>
    public static ToolContext ContextOf(AIFunctionArguments arguments, string tool) =>
        ToolContext.From(arguments) ?? throw new InvalidOperationException($"The tool '{tool}' is called through the tool pipeline, which gives it its context.");
}

/// <summary>The function of a delegation tool (design 04, section 10.2): it runs the delegate as a child run of the calling run, through
/// <see cref="DelegationExecutor"/>.</summary>
/// <param name="binding">The delegate.</param>
internal sealed class DelegateFunction(DelegateBinding binding) : AIFunction
{
    public DelegateBinding Binding { get; } = binding;

    public override string Name => Binding.ToolName;

    public override string Description => Binding.Description;

    public override JsonElement JsonSchema => OrchestrationToolsSchemas.Delegate;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = OrchestrationTools.ContextOf(arguments, Name);
        var task = OrchestrationTools.Text(arguments, "task");
        if (string.IsNullOrWhiteSpace(task))
        {
            throw new ToolException($"The call of '{Name}' gives no task.", AgentErrorCodes.ToolArgumentsInvalid);
        }

        return await new DelegationExecutor(context.Services).ExecuteAsync(Binding, task, context, cancellationToken);
    }
}

/// <summary>The function of a handoff tool (design 04, section 10.3): it checks the handoff and says so to the model; the step's commit sets
/// the session's active agent, from the journal (<see cref="HandoffExecutor"/>).</summary>
/// <param name="target">The agent the conversation is handed to.</param>
/// <param name="description">What the model is told.</param>
internal sealed class HandoffFunction(string target, string description) : AIFunction
{
    public string Target { get; } = target;

    public override string Name => OrchestrationTools.HandoffTool(Target);

    public override string Description { get; } = description;

    public override JsonElement JsonSchema => OrchestrationToolsSchemas.Handoff;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = OrchestrationTools.ContextOf(arguments, Name);
        return await new HandoffExecutor(context.Services).ExecuteAsync(Target, context, cancellationToken);
    }
}

// The schemas, read once.
internal static class OrchestrationToolsSchemas
{
    public static readonly JsonElement Delegate = JsonElement.Parse("""
        {"type":"object","properties":{"task":{"type":"string","description":"The task, complete in itself: the agent sees nothing else of this conversation."}},"required":["task"],"additionalProperties":false}
        """);

    public static readonly JsonElement Handoff = JsonElement.Parse("""
        {"type":"object","properties":{"reason":{"type":"string","description":"Why the conversation is handed over."}},"additionalProperties":false}
        """);
}

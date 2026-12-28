using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Artefacts;
using Prism.Studio.Canvas;
using Prism.Studio.Nodes.Execution;

namespace Prism.Studio.Nodes.Types;

/// <summary>What the nodes that wait share (T7.3): the run they need, and their question on the port <c>wait:&lt;node&gt;</c>.</summary>
internal static class Waiting
{
    public static RunActivationContext RunOf(NodeExecution execution, string what) =>
        execution.Run is { InstanceId: { Length: > 0 } } run ? run : throw new NodeFailedException(NodeCodes.Unavailable, $"This host cannot {what}: the run is not a workflow instance.");

    public static ValueTask<NodeResult> AskAsync(NodeExecution execution, object data, CancellationToken cancellationToken) =>
        execution.AskAsync(NodeRequestKinds.Wait, JsonSerializer.SerializeToElement(data), cancellationToken);

    public static TimeSpan? Duration(JsonElement inputs, string property) =>
        FlowNodeFactory.Text(inputs, property) is { Length: > 0 } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var duration) && duration >= TimeSpan.Zero
            ? duration
            : null;

    public static string Iso(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}

/// <summary>
/// Delay (L05, section 6): waits for a time (<c>duration</c>) or until a moment (<c>until</c>, a reference to a time). The instance parks on the
/// node's wait without holding a process; the runtime's timer answers it when the time comes (<see cref="INodeTimers"/>), and the node writes
/// <c>firedAt</c>. A time already past does not wait.
/// </summary>
public sealed class DelayNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "delay";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly TimeProvider _time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        private readonly INodeTimers? _timers = services.GetService<INodeTimers>();

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var now = _time.GetUtcNow();
            var due = Text(execution.Inputs, "until") is { Length: > 0 } until
                ? DateTimeOffset.TryParse(until, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var moment)
                    ? moment
                    : throw new NodeFailedException(RunLimits.InputFailedCode, $"The delay '{NodeId}' was to wait until '{until}', which is not a time.")
                : now + (Waiting.Duration(execution.Inputs, "duration") ?? TimeSpan.Zero);
            if (due <= now)
            {
                return NodeResult.WithOutputs(new { firedAt = Waiting.Iso(now) });
            }

            var run = Waiting.RunOf(execution, "wait for a time");
            var timers = _timers ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host has no timers.");
            await timers.ScheduleAsync(run, NodeId, execution.Step, due, cancellationToken).ConfigureAwait(false);
            return await Waiting.AskAsync(execution, new { wait = NodeWaits.Timer, due = Waiting.Iso(due) }, cancellationToken).ConfigureAwait(false);
        }

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
            ValueTask.FromResult(NodeResult.WithOutputs(new { firedAt = NodeWaits.Text(reply, "firedAt") ?? Waiting.Iso(_time.GetUtcNow()) }));
    }
}

/// <summary>
/// Wait for an event (L05, section 6): parks until the runtime delivers an event of the node's <c>topic</c> in the workspace, with its
/// <c>correlationKey</c> where the node sets one, and writes it as <c>event</c>; after <c>timeout</c>, the node continues on its port
/// <c>timeout</c> instead.
/// </summary>
public sealed class WaitEventNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "wait-event";

    /// <summary>The port taken when the wait times out.</summary>
    public const string TimeoutPort = "timeout";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly TimeProvider _time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        private readonly INodeTimers? _timers = services.GetService<INodeTimers>();
        private readonly JsonElement _config = node.Config;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var topic = Text(execution.Inputs, "topic") is { Length: > 0 } t ? t : throw new NodeFailedException(RunLimits.InputFailedCode, $"The node '{NodeId}' waits for no topic.");
            var run = Waiting.RunOf(execution, "wait for an event");
            string? expires = null;
            if (Waiting.Duration(execution.Inputs, "timeout") is { } timeout)
            {
                var timers = _timers ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host has no timers.");
                var due = _time.GetUtcNow() + timeout;
                await timers.ScheduleAsync(run, NodeId, execution.Step, due, cancellationToken).ConfigureAwait(false);
                expires = Waiting.Iso(due);
            }

            // The rule an event must hold, as written, with what it reads of the run resolved now: the runtime judges it on each event (T9.4).
            object? match = null;
            if (_config.ValueKind == JsonValueKind.Object && _config.TryGetProperty("match", out var written) && written.ValueKind == JsonValueKind.Object)
            {
                match = new { rule = written.Clone(), values = await FlowRules.ResolveBesidesEventAsync(written, execution.References, cancellationToken).ConfigureAwait(false) };
            }

            return await Waiting.AskAsync(execution, new { wait = NodeWaits.Event, topic, correlationKey = Text(execution.Inputs, "correlationKey"), expires, match }, cancellationToken)
                .ConfigureAwait(false);
        }

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            if (reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("timeout", out var timedOut) && timedOut.ValueKind == JsonValueKind.True)
            {
                return ValueTask.FromResult(new NodeResult(TimeoutPort) { Outputs = JsonSerializer.SerializeToElement(new { @event = (object?)null }) });
            }

            var received = reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("event", out var value) ? value : default;
            return ValueTask.FromResult(NodeResult.WithOutputs(new Dictionary<string, JsonElement> { ["event"] = received.ValueKind == JsonValueKind.Undefined ? Prism.Studio.Plans.PlanJson.EmptyObject : received }));
        }
    }
}

/// <summary>
/// Subflow (L05, sections 4.1 and 6): starts the flow the plan pins (<c>flow</c>, <c>flowVersion</c>) as a child instance with the key
/// <c>&lt;run&gt;/&lt;node&gt;/&lt;step&gt;</c>, so that a replayed step starts it once; the child's input is the node's <c>inputs</c>, with the
/// parent's query, user and session, one level deeper; the instance parks until the runtime answers that the child has ended. A completed child
/// gives the node its result as <c>output</c> and <c>text</c>; a child that did not complete is the node's failure, which its <c>onError</c>
/// handles. A child deeper than the run's limit fails the run with <c>run.depth_limit</c>.
/// </summary>
public sealed class SubflowNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "subflow";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly ISubflowLauncher? _launcher = services.GetService<ISubflowLauncher>();

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var name = Text(execution.Inputs, "flow") is { Length: > 0 } f ? f : throw new NodeFailedException(RunLimits.InputFailedCode, $"The subflow '{NodeId}' names no flow.");
            var version = Text(execution.Inputs, "flowVersion") is { Length: > 0 } v ? v : throw new NodeFailedException(RunLimits.InputFailedCode, $"The subflow '{NodeId}' pins no version of '{name}'.");
            var depth = FlowLimits.ChildDepth(execution.Run, Limits, NodeId);
            var run = Waiting.RunOf(execution, "start a subflow");
            var launcher = _launcher ?? throw new NodeFailedException(NodeCodes.Unavailable, "This host cannot start subflows.");
            var parent = AgentRunInput.From(await execution.Context.ReadStateAsync<JsonElement>(RunInputExecutor.StateKey, RunInputExecutor.StateScope, cancellationToken).ConfigureAwait(false));
            var inputs = execution.Inputs.ValueKind == JsonValueKind.Object && execution.Inputs.TryGetProperty("inputs", out var given) && given.ValueKind == JsonValueKind.Object
                ? given
                : Prism.Studio.Plans.PlanJson.EmptyObject;
            var input = new AgentRunInput
            {
                Query = parent.Query,
                Inputs = inputs,
                UserId = parent.UserId,
                Session = parent.Session,
                Depth = depth,
                Parent = new FlowParent(run.Run.Value, run.InstanceId!, NodeId),
            };
            var instance = await launcher.StartAsync(run, new ArtefactRef(ArtefactKind.Workflow, name, version), input.ToJson(), NodeWaits.ChildKey(run.Run, NodeId, execution.Step), cancellationToken)
                .ConfigureAwait(false);
            return await Waiting.AskAsync(execution, new { wait = NodeWaits.Child, instance }, cancellationToken).ConfigureAwait(false);
        }

        protected internal override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
        {
            var status = NodeWaits.Text(reply, "status");
            if (!string.Equals(status, "Completed", StringComparison.Ordinal))
            {
                throw new NodeFailedException(NodeWaits.ChildFailedCode, $"The subflow of '{NodeId}' ended {status ?? "without a status"}: {NodeWaits.Text(reply, "reason") ?? "no reason was given."}");
            }

            var result = reply.TryGetProperty("result", out var r) ? r : default;
            var output = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("output", out var o) ? o : result;
            var text = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            return ValueTask.FromResult(NodeResult.WithOutputs(new Dictionary<string, JsonElement>
            {
                ["output"] = output.ValueKind == JsonValueKind.Undefined ? JsonSerializer.SerializeToElement<object?>(null) : output,
                ["text"] = JsonSerializer.SerializeToElement(text ?? string.Empty),
            }));
        }
    }
}

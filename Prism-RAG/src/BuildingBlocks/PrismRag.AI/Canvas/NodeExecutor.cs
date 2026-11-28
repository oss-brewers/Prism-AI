using Microsoft.Agents.AI.Workflows;

namespace PrismRag.AI.Canvas;

/// <summary>
/// What an edge carries (design document 04, section 5.1): which node finished, on which output port, and at which
/// step of the run. Data does not travel along edges; it lives in workflow state.
/// </summary>
/// <param name="FromNodeId">The node that finished.</param>
/// <param name="Port">The output port it chose.</param>
/// <param name="Step">How many nodes have run before the one it activates.</param>
public sealed record NodeActivation(string FromNodeId, string Port, int Step);

/// <summary>A node began.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Step">Its step in the run.</param>
public sealed class NodeStartedEvent(string NodeId, int Step) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>Its step in the run.</summary>
    public int Step { get; } = Step;
}

/// <summary>A node finished, on an output port.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Port">The port it chose.</param>
/// <param name="Duration">How long it ran.</param>
public sealed class NodeCompletedEvent(string NodeId, string Port, TimeSpan Duration) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>The port it chose.</summary>
    public string Port { get; } = Port;

    /// <summary>How long it ran.</summary>
    public TimeSpan Duration { get; } = Duration;
}

/// <summary>A node failed.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Code">A stable code of the failure, such as <c>run.step_limit</c>.</param>
/// <param name="Message">What went wrong.</param>
/// <param name="Duration">How long it ran before it failed.</param>
public sealed class NodeFailedEvent(string NodeId, string Code, string Message, TimeSpan Duration) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>A stable code of the failure.</summary>
    public string Code { get; } = Code;

    /// <summary>What went wrong.</summary>
    public string Message { get; } = Message;

    /// <summary>How long it ran before it failed.</summary>
    public TimeSpan Duration { get; } = Duration;
}

/// <summary>The limits of a run (design document 04, section 6): the step limit is checked by every node before it runs.</summary>
/// <param name="MaximumSteps">The most nodes one run may execute.</param>
public sealed record RunLimits(int MaximumSteps = RunLimits.DefaultMaximumSteps)
{
    /// <summary>The step limit unless a canvas or the deployment sets another.</summary>
    public const int DefaultMaximumSteps = 500;

    /// <summary>The code a run fails with when it would take more steps than its limit.</summary>
    public const string StepLimitCode = "run.step_limit";

    /// <summary>The code a run fails with when one execution segment runs longer than the host allows.</summary>
    public const string TimeLimitCode = "run.time_limit";

    /// <summary>The code a node fails with when its work throws a failure that may pass, such as a port that is not reachable for a while.</summary>
    public const string TransientFailureCode = "node.transient";

    /// <summary>The code a node fails with when its work throws.</summary>
    public const string NodeFailedCode = "node.failed";
}

/// <summary>A run went past one of its limits.</summary>
public sealed class RunLimitExceededException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RunLimitExceededException()
        : this(RunLimits.StepLimitCode, "The run went past its limit.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public RunLimitExceededException(string message)
        : this(RunLimits.StepLimitCode, message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public RunLimitExceededException(string message, Exception innerException)
        : base(message, innerException) => Code = RunLimits.StepLimitCode;

    /// <summary>Creates the exception for a limit.</summary>
    public RunLimitExceededException(string code, string message)
        : base(message) => Code = code;

    /// <summary>The code of the limit.</summary>
    public string Code { get; }
}

/// <summary>What a node's work decided: the port to continue on.</summary>
/// <param name="Port">The output port.</param>
public sealed record NodeResult(string Port)
{
    /// <summary>Continue on the default port.</summary>
    public static NodeResult Default { get; } = new(CanvasEdge.DefaultPort);
}

/// <summary>
/// The base of every node executor (design document 04, section 5.2). For each activation it checks the run's step
/// limit, counted along the activations, emits <see cref="NodeStartedEvent"/>, runs the node's work, emits <see cref="NodeCompletedEvent"/> or
/// <see cref="NodeFailedEvent"/> with the duration, and activates the next nodes on the port the work chose. The
/// error policy and the variable store complete it in Phase 6.
/// </summary>
public abstract class NodeExecutor : Executor<NodeActivation>
{
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the executor of a node.</summary>
    /// <param name="executorId">The executor's id, <c>&lt;type&gt;:&lt;nodeId&gt;</c>.</param>
    /// <param name="nodeId">The node it runs.</param>
    /// <param name="limits">The run's limits.</param>
    /// <param name="timeProvider">The clock durations are measured by.</param>
    protected NodeExecutor(string executorId, string nodeId, RunLimits? limits = null, TimeProvider? timeProvider = null)
        : base(executorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        NodeId = nodeId;
        Limits = limits ?? new RunLimits();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The node it runs.</summary>
    public string NodeId { get; }

    /// <summary>The run's limits.</summary>
    public RunLimits Limits { get; }

    /// <inheritdoc />
    public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var step = message.Step + 1;
        if (step > Limits.MaximumSteps)
        {
            var limit = new RunLimitExceededException(RunLimits.StepLimitCode, $"The run took more than {Limits.MaximumSteps} steps.");
            await context.AddEventAsync(new NodeFailedEvent(NodeId, limit.Code, limit.Message, TimeSpan.Zero), cancellationToken).ConfigureAwait(false);
            throw limit;
        }

        await context.AddEventAsync(new NodeStartedEvent(NodeId, step), cancellationToken).ConfigureAwait(false);

        NodeResult result;
        try
        {
            result = await ExecuteAsync(message, context, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var code = exception switch
            {
                RunLimitExceededException exceeded => exceeded.Code,
                PrismRag.Abstractions.Errors.TransientPortException => RunLimits.TransientFailureCode,
                _ => RunLimits.NodeFailedCode,
            };
            await context.AddEventAsync(new NodeFailedEvent(NodeId, code, exception.Message, _timeProvider.GetElapsedTime(started)), cancellationToken).ConfigureAwait(false);
            throw;
        }

        await context.AddEventAsync(new NodeCompletedEvent(NodeId, result.Port, _timeProvider.GetElapsedTime(started)), cancellationToken).ConfigureAwait(false);
        await context.SendMessageAsync(new NodeActivation(NodeId, result.Port, step), targetId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The node's work. It returns the port to continue on.</summary>
    protected abstract ValueTask<NodeResult> ExecuteAsync(NodeActivation activation, IWorkflowContext context, CancellationToken cancellationToken);

    /// <summary>The output types the node yields; none unless it is one the workflow takes its output from.</summary>
    protected virtual IEnumerable<Type> YieldedTypes => [];

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>().YieldsOutputTypes(YieldedTypes);
}

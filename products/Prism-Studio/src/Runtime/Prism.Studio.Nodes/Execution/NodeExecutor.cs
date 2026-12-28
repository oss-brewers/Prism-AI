using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;

using Prism.Studio.Canvas;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Nodes.Execution;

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
/// <param name="Usage">The model tokens it used, when it used a model.</param>
/// <param name="Inputs">A summary of its resolved inputs for the run's trace, secret values redacted; not a public event's.</param>
/// <param name="Outputs">A summary of its outputs for the run's trace, secret values redacted; not a public event's.</param>
public sealed class NodeCompletedEvent(string NodeId, string Port, TimeSpan Duration, NodeUsage? Usage = null, string? Inputs = null, string? Outputs = null) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>The port it chose.</summary>
    public string Port { get; } = Port;

    /// <summary>How long it ran.</summary>
    public TimeSpan Duration { get; } = Duration;

    /// <summary>The model tokens it used, when it used a model.</summary>
    public NodeUsage? Usage { get; } = Usage;

    /// <summary>A summary of its resolved inputs.</summary>
    public string? Inputs { get; } = Inputs;

    /// <summary>A summary of its outputs.</summary>
    public string? Outputs { get; } = Outputs;

    /// <summary>True when the node has an outside effect and a dry run gave its declared result in place of executing it (T11.1).</summary>
    public bool DryRun { get; init; }

    /// <summary>How many times its error policy tried the work again before it finished.</summary>
    public int Retries { get; init; }
}

/// <summary>A node failed: the run fails with it, unless its error policy handled the failure.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Code">A stable code of the failure, such as <c>run.step_limit</c>.</param>
/// <param name="Message">What went wrong, with any secret value redacted.</param>
/// <param name="Duration">How long it ran before it failed.</param>
/// <param name="Handled">True when the node's error policy chose a port in its place, so that the run goes on.</param>
public sealed class NodeFailedEvent(string NodeId, string Code, string Message, TimeSpan Duration, bool Handled = false) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>A stable code of the failure.</summary>
    public string Code { get; } = Code;

    /// <summary>What went wrong.</summary>
    public string Message { get; } = Message;

    /// <summary>How long it ran before it failed.</summary>
    public TimeSpan Duration { get; } = Duration;

    /// <summary>True when the node's error policy handled the failure.</summary>
    public bool Handled { get; } = Handled;
}

/// <summary>A node made a file the run hands to its caller: a generated document, a chart, a sandbox's output.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Name">The file's name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="BlobKey">Where it is kept, under the run's blob prefix.</param>
/// <param name="SizeBytes">Its length.</param>
public sealed class NodeAttachmentEvent(string NodeId, string Name, string MediaType, string BlobKey, long SizeBytes) : WorkflowEvent(NodeId)
{
    /// <summary>The node.</summary>
    public string NodeId { get; } = NodeId;

    /// <summary>The file's name.</summary>
    public string Name { get; } = Name;

    /// <summary>Its media type.</summary>
    public string MediaType { get; } = MediaType;

    /// <summary>Where it is kept.</summary>
    public string BlobKey { get; } = BlobKey;

    /// <summary>Its length.</summary>
    public long SizeBytes { get; } = SizeBytes;
}

/// <summary>The model tokens a node used.</summary>
/// <param name="InputTokens">The tokens of the prompts.</param>
/// <param name="OutputTokens">The tokens of the answers.</param>
public sealed record NodeUsage(long InputTokens, long OutputTokens)
{
    /// <summary>Both together.</summary>
    public long TotalTokens => InputTokens + OutputTokens;

    /// <summary>What the calls cost, in the deployment's currency, when the price is known.</summary>
    public decimal? Cost { get; init; }
}

/// <summary>
/// The limits of a run (design document 04, section 6.6): steps and model tokens are checked by every node, the depth of
/// child runs by the child run coordinator, and the time of an execution segment by the workflow host. They are the
/// settings under <see cref="Section"/>.
/// </summary>
/// <param name="MaximumSteps">The most nodes one run may execute.</param>
/// <remarks>
/// The step limit counts every node the run starts, across its checkpoints and resumes (<see cref="RunStepCounter"/>), so a
/// node reached by several paths counts once for each start; a node that waited for a reply and takes it up again does not
/// start again.
/// </remarks>
public sealed record RunLimits(int MaximumSteps = RunLimits.DefaultMaximumSteps)
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Runs:Limits";

    /// <summary>The step limit unless a canvas or the deployment sets another.</summary>
    public const int DefaultMaximumSteps = 500;

    /// <summary>The depth of child runs unless the deployment sets another.</summary>
    public const int DefaultMaximumDepth = 3;

    /// <summary>The code a run fails with when it would start more nodes than its step limit.</summary>
    public const string StepLimitCode = "run.step_limit";

    /// <summary>The code a run fails with when one execution segment runs longer than the host allows.</summary>
    public const string TimeLimitCode = "run.time_limit";

    /// <summary>The code a run fails with when its nodes used more model tokens than its limit.</summary>
    public const string TokenLimitCode = "run.token_limit";

    /// <summary>The code a run fails with when its nodes cost more than its limit.</summary>
    public const string CostLimitCode = "run.cost_limit";

    /// <summary>The code a run fails with when it would start a child run deeper than its limit.</summary>
    public const string DepthLimitCode = "run.depth_limit";

    /// <summary>The code a node fails with when its work throws a failure that may pass, such as a port that is not reachable for a while.</summary>
    public const string TransientFailureCode = "node.transient";

    /// <summary>The code a node fails with when its work throws.</summary>
    public const string NodeFailedCode = "node.failed";

    /// <summary>The code a node fails with when one of its inputs cannot be resolved.</summary>
    public const string InputFailedCode = "node.input";

    /// <summary>The most model tokens one run may use; none unless set.</summary>
    public long? MaximumTokens { get; init; }

    /// <summary>The most the run's nodes may cost, in the deployment's currency; none unless set.</summary>
    public decimal? MaximumCost { get; init; }

    /// <summary>When the run must have finished: a node that starts after it fails the run with <see cref="TimeLimitCode"/>.</summary>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>The most levels of child runs below a run, such as sub-agents of sub-agents.</summary>
    public int MaximumDepth { get; init; } = DefaultMaximumDepth;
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

/// <summary>
/// A node failed with a message that held a secret value: it is thrown in place of the failure, with the message redacted
/// and without the failure as its cause, so that neither the run's events nor the logs carry the secret.
/// </summary>
public sealed class NodeFailedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NodeFailedException()
        : this(RunLimits.NodeFailedCode, "The node failed.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public NodeFailedException(string message)
        : this(RunLimits.NodeFailedCode, message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public NodeFailedException(string message, Exception innerException)
        : base(message, innerException) => Code = RunLimits.NodeFailedCode;

    /// <summary>Creates the exception with its code.</summary>
    public NodeFailedException(string code, string message)
        : base(message) => Code = code;

    /// <summary>The code of the failure.</summary>
    public string Code { get; }
}

/// <summary>What a node's work decided: the port to continue on, and the outputs it wrote.</summary>
/// <param name="Port">The output port.</param>
public sealed record NodeResult(string Port)
{
    /// <summary>Continue on the default port.</summary>
    public static NodeResult Default { get; } = new(CanvasEdge.DefaultPort);

    /// <summary>The node asked for a reply and waits for it: it does not finish now.</summary>
    public static NodeResult Waiting { get; } = new(CanvasEdge.DefaultPort) { IsWaiting = true };

    /// <summary>The node's named outputs, a JSON object later nodes reference as <c>{{nodeId.name}}</c>; null for none.</summary>
    public JsonElement? Outputs { get; init; }

    /// <summary>The model tokens the node used, counted against the run's token limit.</summary>
    public NodeUsage? Usage { get; init; }

    /// <summary>True when the node waits for a reply to its request.</summary>
    public bool IsWaiting { get; init; }

    /// <summary>True when the node has an outside effect that a dry run did not execute: its outputs are its declared result (T11.1).</summary>
    public bool DryRun { get; init; }

    /// <summary>Continue on the default port with outputs.</summary>
    public static NodeResult WithOutputs(object outputs) => Default with { Outputs = outputs as JsonElement? ?? JsonSerializer.SerializeToElement(outputs) };
}

/// <summary>
/// Records the effects of a run's nodes by idempotency key (design document 04, section 6.4), so that a node whose
/// effect must not be repeated finds out that it may have happened before the run was recovered.
/// </summary>
public interface IRunEffectLedger
{
    /// <summary>Records that an effect begins; false when the key was recorded before.</summary>
    ValueTask<bool> BeginAsync(RunActivationContext run, string key, CancellationToken cancellationToken);

    /// <summary>Records that an effect happened.</summary>
    ValueTask CompleteAsync(RunActivationContext run, string key, CancellationToken cancellationToken);
}

/// <summary>The idempotency keys of the effects of a run's nodes: (run, node, step, call index) (design document 04, section 6.4).</summary>
public static class IdempotencyKeys
{
    /// <summary>The key of one effect; the same when the node runs again for the same step after a recovery.</summary>
    public static string For(RunId? run, string nodeId, int step, int callIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentOutOfRangeException.ThrowIfNegative(callIndex);
        return $"{(run is { } id ? id.ToString() : "local")}/{nodeId}/{step.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{callIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
    }
}

/// <summary>One activation of a node, as its work sees it.</summary>
public sealed class NodeExecution
{
    private readonly NodeExecutor _owner;

    internal NodeExecution(NodeExecutor owner, NodeActivation activation, IWorkflowContext context, VariableStore variables, ReferenceResolver references, JsonElement inputs, int attempt, RunActivationContext? run)
    {
        _owner = owner;
        Activation = activation;
        Context = context;
        Variables = variables;
        References = references;
        Inputs = inputs;
        Attempt = attempt;
        Run = run;
    }

    /// <summary>The activation.</summary>
    public NodeActivation Activation { get; }

    /// <summary>The node's step in the run.</summary>
    public int Step => Activation.Step + 1;

    /// <summary>The workflow context.</summary>
    public IWorkflowContext Context { get; }

    /// <summary>The run's variables.</summary>
    public VariableStore Variables { get; }

    /// <summary>Resolves references and renders templates the node reads itself.</summary>
    public ReferenceResolver References { get; }

    /// <summary>The node's configuration with every reference resolved and every template rendered, without its error policy. An empty object for a node built without its definition.</summary>
    public JsonElement Inputs { get; }

    /// <summary>Which attempt this is under the error policy, from 1.</summary>
    public int Attempt { get; }

    /// <summary>The run, for a canvas compiled for one.</summary>
    public RunActivationContext? Run { get; }

    /// <summary>The idempotency key of one of the node's effects in this step, which a tool that accepts one is given.</summary>
    public string IdempotencyKey(int callIndex = 0) => IdempotencyKeys.For(Run?.Run, _owner.NodeId, Step, callIndex);

    /// <summary>
    /// Asks for a reply through the node's request port of the kind and suspends the run until it comes; the node's
    /// <see cref="NodeExecutor.ResumeAsync"/> is then given it. Return the result to the base.
    /// </summary>
    /// <exception cref="InvalidOperationException">The node's type declares no request port of the kind.</exception>
    public ValueTask<NodeResult> AskAsync(string kind, JsonElement request, CancellationToken cancellationToken) => _owner.AskAsync(this, kind, request, cancellationToken);

    /// <summary>
    /// Sends a message to another executor of the node, such as the entry of Prism-Agents' agent node, and waits: the node finishes when that
    /// executor's answer is handed back to <see cref="NodeExecutor.ResumeWithAsync"/>, which gives it to <see cref="NodeExecutor.ResumeAsync"/>.
    /// Return the result to the base.
    /// </summary>
    public ValueTask<NodeResult> AwaitReplyAsync(object message, string targetId, CancellationToken cancellationToken) => _owner.AwaitReplyAsync(this, message, targetId, cancellationToken);

    /// <summary>
    /// Records that an effect begins. False when it was recorded before, in a run that was recovered: the effect may have
    /// happened, so a node whose effect must not be repeated asks for confirmation instead. True outside a run.
    /// </summary>
    public async ValueTask<bool> BeginEffectAsync(int callIndex, CancellationToken cancellationToken) =>
        Run is not { } run || _owner.Ledger is not { } ledger || await ledger.BeginAsync(run, IdempotencyKey(callIndex), cancellationToken).ConfigureAwait(false);

    /// <summary>Records that an effect happened.</summary>
    public async ValueTask CompleteEffectAsync(int callIndex, CancellationToken cancellationToken)
    {
        if (Run is { } run && _owner.Ledger is { } ledger)
        {
            await ledger.CompleteAsync(run, IdempotencyKey(callIndex), cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The base of every node executor (design document 04, section 5.2). For each activation it counts the start against the
/// run's step limit (<see cref="RunStepCounter"/>) and checks its token limit; emits <see cref="NodeStartedEvent"/>; resolves the node's configuration from the variable store; runs
/// the node's work under its error policy (retries with a delay, then fail, default outputs or the error port); writes the
/// outputs to the <c>nodes</c> scope; emits <see cref="NodeCompletedEvent"/> or <see cref="NodeFailedEvent"/> with the
/// duration; and activates the next nodes on the port chosen. A node may ask for a reply through its request port: the
/// run suspends, and the reply is handed to <see cref="ResumeAsync"/>, after which the node finishes as it would have. A
/// secret value of the environment never reaches the outputs, an event or a failure's message.
/// </summary>
public abstract class NodeExecutor : Executor<NodeActivation>, IResettableExecutor
{
    /// <summary>The state scope a node keeps its question in while it waits for the reply.</summary>
    public const string AskScope = "ask";

    /// <summary>The state scope of the run's own bookkeeping: its input and its usage.</summary>
    public const string RunScope = "run";

    /// <summary>The key of the run's model token usage in <see cref="RunScope"/>, as a checkpoint of an earlier build holds it.</summary>
    public const string UsageKey = "usage";

    /// <summary>The scope of each executor's model token usage, keyed by the executor (D-R1-60).</summary>
    public const string UsageScope = "usage";

    /// <summary>The scope of each executor's cost, keyed by the executor.</summary>
    public const string CostScope = "cost";

    /// <summary>The state scope of the run's node starts, which the step limit counts: each executor's under its id.</summary>
    public const string StepsScope = "steps";

    private readonly TimeProvider _timeProvider;
    private readonly JsonElement? _config;
    private readonly ErrorPolicy _policy;
    private readonly IRunBlobStore? _blobs;
    private readonly RunActivationContext? _run;
    private readonly CanvasNodePlacement? _placement;
    private readonly TemplateRenderer _renderer;
    private readonly IReadOnlySet<string> _ports;
    private readonly RunStepCounter _steps;

    // The starts this executor made in the superstep under way, which its own key in the state already holds.
    private int _startedInSuperstep;

    /// <summary>Creates the executor of a node that reads no configuration through the base, such as a pipeline stage.</summary>
    /// <param name="executorId">The executor's id, <c>&lt;type&gt;:&lt;nodeId&gt;</c>.</param>
    /// <param name="nodeId">The node it runs.</param>
    /// <param name="limits">The run's limits.</param>
    /// <param name="timeProvider">The clock durations are measured by.</param>
    /// <param name="steps">The counter of the workflow's node starts, which the compiler gives its nodes; without it, the executor counts only its own.</param>
    protected NodeExecutor(string executorId, string nodeId, RunLimits? limits = null, TimeProvider? timeProvider = null, RunStepCounter? steps = null)
        : base(executorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        NodeId = nodeId;
        Limits = limits ?? new RunLimits();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _policy = ErrorPolicy.None;
        _renderer = new TemplateRenderer();
        _ports = new HashSet<string>(StringComparer.Ordinal);
        _steps = steps ?? new RunStepCounter();
        _steps.Register(executorId);
    }

    /// <summary>
    /// Creates the executor of a node from its definition: its configuration is resolved before each attempt and its
    /// error policy applies. The services give the clock, the run's limits, the blob store, the effect ledger, and what
    /// the compiler hands the node: the run (<see cref="RunActivationContext"/>), the node's place
    /// (<see cref="CanvasNodePlacement"/>), its request ports (<see cref="NodeRequestPorts"/>) and the counter of the
    /// workflow's node starts (<see cref="RunStepCounter"/>).
    /// </summary>
    /// <exception cref="FormatException">The node's error policy is malformed.</exception>
    protected NodeExecutor(string executorId, NodeDefinition node, IServiceProvider services)
        : base(executorId)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(services);
        NodeId = node.Id;
        Limits = services.GetService<RunLimits>() ?? new RunLimits();
        _timeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;
        _policy = ErrorPolicy.FromConfig(node.Config);
        _config = ErrorPolicy.WithoutPolicy(node.Config);
        _blobs = services.GetService<IRunBlobStore>();
        _run = services.GetService<RunActivationContext>();
        _placement = services.GetService<CanvasNodePlacement>();
        _renderer = services.GetService<TemplateRenderer>() ?? new TemplateRenderer();
        _ports = services.GetService<NodeRequestPorts>()?.Kinds ?? new HashSet<string>(StringComparer.Ordinal);
        Ledger = services.GetService<IRunEffectLedger>();
        _steps = services.GetService<RunStepCounter>() ?? new RunStepCounter();
        _steps.Register(executorId);
    }

    /// <summary>The node it runs.</summary>
    public string NodeId { get; }

    /// <summary>The run's limits.</summary>
    public RunLimits Limits { get; }

    internal IRunEffectLedger? Ledger { get; }

    /// <summary>The stable code of a node's failure.</summary>
    public static string CodeOf(Exception exception) => exception switch
    {
        RunLimitExceededException exceeded => exceeded.Code,
        NodeFailedException failed => failed.Code,
        TransientPortException => RunLimits.TransientFailureCode,
        TemplateException template => template.Code,
        VariableNotFoundException => RunLimits.InputFailedCode,
        _ when MayPass(exception) => RunLimits.TransientFailureCode,
        _ => RunLimits.NodeFailedCode,
    };

    /// <summary>
    /// Whether a failure may pass: a port's transient failure, or a database that did not answer or answered with a
    /// failure that may pass (one shutting down in a rolling upgrade, a serialisation failure), however EF Core wrapped
    /// it. Without this a document in flight during an upgrade failed for good on its first attempt (D-R1-35).
    /// </summary>
    private static bool MayPass(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is TransientPortException or System.Data.Common.DbException { IsTransient: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public override async ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(context);
        var started = _timeProvider.GetTimestamp();
        var step = message.Step + 1;

        // studio.node.execute (L11, section 5): the node id, its type, its step and the port it was reached on, inside the superstep's span.
        using var span = StudioTelemetry.Start(StudioTelemetry.Runtime, "studio.node.execute");
        span?.SetTag("prism.studio.node.id", NodeId).SetTag("prism.studio.node.executor", GetType().Name).SetTag("prism.studio.node.step", step)
            .SetTag("prism.studio.node.port", message.Port);
        if (!await CountStartAsync(context, cancellationToken).ConfigureAwait(false))
        {
            await FailAsync(context, new RunLimitExceededException(RunLimits.StepLimitCode, $"The run started its {Limits.MaximumSteps} nodes, its step limit, before the node '{NodeId}'."), cancellationToken).ConfigureAwait(false);
        }

        if (Limits.MaximumTokens is { } most && (await UsageAsync(context, cancellationToken).ConfigureAwait(false)).Used >= most)
        {
            await FailAsync(context, new RunLimitExceededException(RunLimits.TokenLimitCode, $"The run used its {most} model tokens before the node '{NodeId}'."), cancellationToken).ConfigureAwait(false);
        }

        if (Limits.Deadline is { } deadline && _timeProvider.GetUtcNow() > deadline)
        {
            await FailAsync(context, new RunLimitExceededException(RunLimits.TimeLimitCode, $"The run passed its deadline, {deadline:O}, before the node '{NodeId}'."), cancellationToken).ConfigureAwait(false);
        }

        if (Limits.MaximumCost is { } budget && (await CostAsync(context, cancellationToken).ConfigureAwait(false)).Spent >= budget)
        {
            await FailAsync(context, new RunLimitExceededException(RunLimits.CostLimitCode, $"The run spent its {budget} before the node '{NodeId}'."), cancellationToken).ConfigureAwait(false);
        }

        await context.AddEventAsync(new NodeStartedEvent(NodeId, step), cancellationToken).ConfigureAwait(false);
        await ProcessAsync(message, context, started, (execution, token) => ExecuteAsync(execution, token), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The node's work. It returns the port to continue on and the outputs to write, or <see cref="NodeExecution.AskAsync"/>'s result to wait for a reply.</summary>
    protected abstract ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken);

    /// <summary>
    /// The node's work once the reply to its request has come: it returns the port and outputs as
    /// <see cref="ExecuteAsync"/> does, or asks again. A node that never asks need not override it.
    /// </summary>
    /// <exception cref="NotSupportedException">The node asked, but does not take replies.</exception>
    protected internal virtual ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"The node '{NodeId}' asked for a reply but takes none.");

    /// <summary>The output types the node yields; none unless it is one the workflow takes its output from.</summary>
    protected virtual IEnumerable<Type> YieldedTypes => [];

    /// <summary>Makes the executor ready for another run of a workflow built once: its count of this superstep's starts and the workflow's
    /// counter start again; every other state of a run is in the workflow's state.</summary>
    public ValueTask ResetAsync()
    {
        _startedInSuperstep = 0;
        _steps.Reset();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    protected override ValueTask OnMessageDeliveryStartingAsync(IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        _startedInSuperstep = 0;
        return base.OnMessageDeliveryStartingAsync(context, cancellationToken);
    }

    /// <inheritdoc />
    protected override ValueTask OnCheckpointRestoredAsync(IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        _startedInSuperstep = 0;
        _steps.Reset();
        return base.OnCheckpointRestoredAsync(context, cancellationToken);
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder)
            .ConfigureRoutes(routes => routes.AddHandler<JsonElement>(HandleReplyAsync))
            .SendsMessage<NodeActivation>()
            .SendsMessage<JsonElement>()
            .YieldsOutputTypes(YieldedTypes);

    internal async ValueTask<NodeResult> AskAsync(NodeExecution execution, string kind, JsonElement request, CancellationToken cancellationToken)
    {
        if (!_ports.Contains(kind))
        {
            throw new InvalidOperationException($"The node '{NodeId}' asked for {kind}, but its type declares no request port of that kind.");
        }

        var pending = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["from"] = execution.Activation.FromNodeId,
            ["port"] = execution.Activation.Port,
            ["step"] = execution.Activation.Step,
            ["kind"] = kind,
        });
        await execution.Context.QueueStateUpdateAsync(NodeId, pending, AskScope, cancellationToken).ConfigureAwait(false);
        var question = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["kind"] = kind, ["nodeId"] = NodeId, ["data"] = request });
        await execution.Context.SendMessageAsync(question, NodeRequestKinds.PortId(kind, NodeId), cancellationToken).ConfigureAwait(false);
        return NodeResult.Waiting;
    }

    internal async ValueTask<NodeResult> AwaitReplyAsync(NodeExecution execution, object message, string targetId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        var pending = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["from"] = execution.Activation.FromNodeId,
            ["port"] = execution.Activation.Port,
            ["step"] = execution.Activation.Step,
            ["kind"] = "reply",
        });
        await execution.Context.QueueStateUpdateAsync(NodeId, pending, AskScope, cancellationToken).ConfigureAwait(false);
        await execution.Context.SendMessageAsync(message, targetId, cancellationToken).ConfigureAwait(false);
        return NodeResult.Waiting;
    }

    /// <summary>Hands the node the answer it waits for after <see cref="NodeExecution.AwaitReplyAsync"/>, from a handler of the subclass's own.</summary>
    protected ValueTask ResumeWithAsync(JsonElement reply, IWorkflowContext context, CancellationToken cancellationToken) => HandleReplyAsync(reply, context, cancellationToken);

    // The reply to the node's request: the node takes up its work where it waited.
    private async ValueTask HandleReplyAsync(JsonElement reply, IWorkflowContext context, CancellationToken cancellationToken)
    {
        var pending = await context.ReadStateAsync<JsonElement>(NodeId, AskScope, cancellationToken).ConfigureAwait(false);
        if (pending.ValueKind != JsonValueKind.Object || !pending.TryGetProperty("step", out var step))
        {
            return;
        }

        await context.QueueStateUpdateAsync(NodeId, JsonSerializer.SerializeToElement(new { answered = true }), AskScope, cancellationToken).ConfigureAwait(false);
        var activation = new NodeActivation(pending.GetProperty("from").GetString()!, pending.GetProperty("port").GetString()!, step.GetInt32());
        await ProcessAsync(activation, context, _timeProvider.GetTimestamp(), (execution, token) => ResumeAsync(execution, reply.Clone(), token), cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ProcessAsync(NodeActivation message, IWorkflowContext context, long started, Func<NodeExecution, CancellationToken, ValueTask<NodeResult>> work, CancellationToken cancellationToken)
    {
        var environment = _run?.Environment ?? EnvironmentVariables.Empty;
        var variables = new VariableStore(context, _blobs, _run);
        var references = new ReferenceResolver(variables, environment, _placement, _renderer);
        ErrorPolicyOutcome outcome;
        var resolved = Prism.Studio.Plans.PlanJson.EmptyObject;
        try
        {
            outcome = await new ErrorPolicyExecutor(_policy, _timeProvider).ExecuteAsync(
                async (attempt, token) =>
                {
                    var inputs = _config is { } config ? await references.ResolveValueAsync(config, token).ConfigureAwait(false) : Prism.Studio.Plans.PlanJson.EmptyObject;
                    resolved = inputs;
                    return await work(new NodeExecution(this, message, context, variables, references, inputs, attempt, _run), token).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var code = CodeOf(exception);
            var redacted = environment.Redact(exception.Message);
            var took = _timeProvider.GetElapsedTime(started);
            await context.AddEventAsync(new NodeFailedEvent(NodeId, code, redacted, took), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(redacted, exception.Message, StringComparison.Ordinal))
            {
                throw new NodeFailedException(code, redacted);
            }

            throw;
        }

        if (outcome.Result.IsWaiting)
        {
            return;
        }

        if (outcome.Error is { } handled)
        {
            await context.AddEventAsync(new NodeFailedEvent(NodeId, CodeOf(handled), environment.Redact(handled.Message), _timeProvider.GetElapsedTime(started), Handled: true), cancellationToken).ConfigureAwait(false);
        }

        if (outcome.Result.Usage is { } usage)
        {
            var (used, own) = await UsageAsync(context, cancellationToken).ConfigureAwait(false);
            var total = used + usage.TotalTokens;
            await context.QueueStateUpdateAsync(Id, JsonSerializer.SerializeToElement(own + usage.TotalTokens), UsageScope, cancellationToken).ConfigureAwait(false);
            if (Limits.MaximumTokens is { } most && total > most)
            {
                await FailAsync(context, new RunLimitExceededException(RunLimits.TokenLimitCode, $"The run used {total} model tokens, more than its {most}."), cancellationToken).ConfigureAwait(false);
            }

            if (usage.Cost is { } cost)
            {
                var (spent, mine) = await CostAsync(context, cancellationToken).ConfigureAwait(false);
                await context.QueueStateUpdateAsync(Id, JsonSerializer.SerializeToElement(mine + cost), CostScope, cancellationToken).ConfigureAwait(false);
                if (Limits.MaximumCost is { } budget && spent + cost > budget)
                {
                    await FailAsync(context, new RunLimitExceededException(RunLimits.CostLimitCode, $"The run spent {spent + cost}, more than its {budget}."), cancellationToken).ConfigureAwait(false);
                }
            }
        }

        string? outputSummary = null;
        if (outcome.Result.Outputs is { ValueKind: not JsonValueKind.Undefined } outputs)
        {
            var redacted = environment.Redact(outputs);
            await variables.SetOutputsAsync(NodeId, redacted, cancellationToken).ConfigureAwait(false);
            outputSummary = NodeSummaries.Of(redacted);
        }

        var inputSummary = NodeSummaries.Of(environment.Redact(resolved));
        var duration = _timeProvider.GetElapsedTime(started);
        await context.AddEventAsync(new NodeCompletedEvent(NodeId, outcome.Result.Port, duration, outcome.Result.Usage, inputSummary, outputSummary)
        {
            DryRun = outcome.Result.DryRun,
            Retries = Math.Max(0, outcome.Attempts - 1),
        }, cancellationToken).ConfigureAwait(false);
        await context.SendMessageAsync(new NodeActivation(NodeId, outcome.Result.Port, message.Step + 1), targetId: null, cancellationToken).ConfigureAwait(false);
    }

    // Counts a start against the step limit: false when the run started as many nodes as its limit. The state holds each
    // executor's starts as the superstep began, but this executor's own key also holds the starts it made in this one.
    private async ValueTask<bool> CountStartAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        var committed = 0;
        var own = 0;
        foreach (var executor in _steps.Executors)
        {
            var stored = await context.ReadStateAsync<JsonElement>(executor, StepsScope, cancellationToken).ConfigureAwait(false);
            var starts = stored.ValueKind == JsonValueKind.Number ? stored.GetInt32() : 0;
            committed += starts;
            own = string.Equals(executor, Id, StringComparison.Ordinal) ? starts : own;
        }

        if (_steps.TryStart(committed - _startedInSuperstep, Limits.MaximumSteps) is null)
        {
            return false;
        }

        _startedInSuperstep++;
        await context.QueueStateUpdateAsync(Id, JsonSerializer.SerializeToElement(own + 1), StepsScope, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // The model tokens the run's nodes used so far, and this executor's share. Each executor keeps its own in UsageScope, as
    // two nodes that end in one superstep may not both update one key (D-R1-60); a checkpoint of an earlier build holds a
    // run-wide total in RunScope, which still counts. Nodes that end in the same superstep do not see each other's tokens;
    // the next node does.
    private async ValueTask<(long Used, long Own)> UsageAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        var used = Tokens(await context.ReadStateAsync<JsonElement>(UsageKey, RunScope, cancellationToken).ConfigureAwait(false));
        long own = 0;
        foreach (var executor in _steps.Executors)
        {
            var tokens = Tokens(await context.ReadStateAsync<JsonElement>(executor, UsageScope, cancellationToken).ConfigureAwait(false));
            used += tokens;
            own = string.Equals(executor, Id, StringComparison.Ordinal) ? tokens : own;
        }

        return (used, own);
    }

    // What the run's nodes spent so far, and this executor's share; each executor keeps its own, as with tokens.
    private async ValueTask<(decimal Spent, decimal Own)> CostAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        decimal spent = 0;
        decimal own = 0;
        foreach (var executor in _steps.Executors)
        {
            var stored = await context.ReadStateAsync<JsonElement>(executor, CostScope, cancellationToken).ConfigureAwait(false);
            var cost = stored.ValueKind == JsonValueKind.Number ? stored.GetDecimal() : 0;
            spent += cost;
            own = string.Equals(executor, Id, StringComparison.Ordinal) ? cost : own;
        }

        return (spent, own);
    }

    private static long Tokens(JsonElement stored) => stored.ValueKind switch
    {
        JsonValueKind.Number => stored.GetInt64(),
        JsonValueKind.Object when stored.TryGetProperty("tokens", out var tokens) => tokens.GetInt64(),
        _ => 0,
    };

    private async ValueTask FailAsync(IWorkflowContext context, RunLimitExceededException limit, CancellationToken cancellationToken)
    {
        await context.AddEventAsync(new NodeFailedEvent(NodeId, limit.Code, limit.Message, TimeSpan.Zero), cancellationToken).ConfigureAwait(false);
        throw limit;
    }
}

/// <summary>A failure that may pass, such as a target that is not reachable for a while: the node's error policy may retry it.</summary>
public sealed class TransientPortException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TransientPortException()
        : base("The target is not reachable for a while.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public TransientPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public TransientPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The summaries of a node's inputs and outputs in its events (L05, section 5): at most 2,000 characters of each.</summary>
public static class NodeSummaries
{
    /// <summary>The most characters of a summary.</summary>
    public const int Limit = 2000;

    /// <summary>A value's summary.</summary>
    public static string Of(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.Undefined ? string.Empty : value.GetRawText();
        return text.Length <= Limit ? text : text[..Limit];
    }
}

/// <summary>The kinds of request port the compiler bound for a node, which its executor may ask through.</summary>
/// <param name="Kinds">The kinds (<see cref="NodeRequestKinds"/>).</param>
public sealed record NodeRequestPorts(IReadOnlySet<string> Kinds);

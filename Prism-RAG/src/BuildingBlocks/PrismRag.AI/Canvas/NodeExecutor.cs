using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;

namespace PrismRag.AI.Canvas;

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

    /// <summary>The code a node fails with when one of its inputs cannot be resolved.</summary>
    public const string InputFailedCode = "node.input";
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

    /// <summary>The node's named outputs, a JSON object later nodes reference as <c>{{nodeId.name}}</c>; null for none.</summary>
    public JsonElement? Outputs { get; init; }

    /// <summary>Continue on the default port with outputs.</summary>
    public static NodeResult WithOutputs(object outputs) => Default with { Outputs = outputs as JsonElement? ?? JsonSerializer.SerializeToElement(outputs) };
}

/// <summary>One activation of a node, as its work sees it.</summary>
public sealed class NodeExecution
{
    internal NodeExecution(NodeActivation activation, IWorkflowContext context, VariableStore variables, ReferenceResolver references, JsonElement inputs, int attempt, RunActivationContext? run)
    {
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
}

/// <summary>
/// The base of every node executor (design document 04, section 5.2). For each activation it checks the run's step
/// limit, counted along the activations; emits <see cref="NodeStartedEvent"/>; resolves the node's configuration from the
/// variable store; runs the node's work under its error policy (retries with a delay, then fail, default outputs or the
/// error port); writes the outputs to the <c>nodes</c> scope; emits <see cref="NodeCompletedEvent"/> or
/// <see cref="NodeFailedEvent"/> with the duration; and activates the next nodes on the port chosen. A secret value of
/// the environment never reaches the outputs, an event or a failure's message.
/// </summary>
public abstract class NodeExecutor : Executor<NodeActivation>
{
    private readonly TimeProvider _timeProvider;
    private readonly JsonElement? _config;
    private readonly ErrorPolicy _policy;
    private readonly IBlobStore? _blobs;
    private readonly RunActivationContext? _run;
    private readonly CanvasNodePlacement? _placement;
    private readonly TemplateRenderer _renderer;

    /// <summary>Creates the executor of a node that reads no configuration through the base, such as a pipeline stage.</summary>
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
        _policy = ErrorPolicy.None;
        _renderer = new TemplateRenderer();
    }

    /// <summary>
    /// Creates the executor of a node from its definition: its configuration is resolved before each attempt and its
    /// error policy applies. The services give the clock, the run's limits, the blob store, and what the compiler hands
    /// the node: the run (<see cref="RunActivationContext"/>) and the node's place (<see cref="CanvasNodePlacement"/>).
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
        _blobs = services.GetService<IBlobStore>();
        _run = services.GetService<RunActivationContext>();
        _placement = services.GetService<CanvasNodePlacement>();
        _renderer = services.GetService<TemplateRenderer>() ?? new TemplateRenderer();
    }

    /// <summary>The node it runs.</summary>
    public string NodeId { get; }

    /// <summary>The run's limits.</summary>
    public RunLimits Limits { get; }

    /// <summary>The stable code of a node's failure.</summary>
    public static string CodeOf(Exception exception) => exception switch
    {
        RunLimitExceededException exceeded => exceeded.Code,
        NodeFailedException failed => failed.Code,
        TransientPortException => RunLimits.TransientFailureCode,
        TemplateException template => template.Code,
        VariableNotFoundException => RunLimits.InputFailedCode,
        _ => RunLimits.NodeFailedCode,
    };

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

        var environment = _run?.Environment ?? EnvironmentVariables.Empty;
        var variables = new VariableStore(context, _blobs, _run);
        var references = new ReferenceResolver(variables, environment, _placement, _renderer);
        ErrorPolicyOutcome outcome;
        try
        {
            outcome = await new ErrorPolicyExecutor(_policy, _timeProvider).ExecuteAsync(
                async (attempt, token) =>
                {
                    var inputs = _config is { } config ? await references.ResolveValueAsync(config, token).ConfigureAwait(false) : CanvasJson.EmptyObject;
                    return await ExecuteAsync(new NodeExecution(message, context, variables, references, inputs, attempt, _run), token).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var code = CodeOf(exception);
            var redacted = environment.Redact(exception.Message);
            await context.AddEventAsync(new NodeFailedEvent(NodeId, code, redacted, _timeProvider.GetElapsedTime(started)), cancellationToken).ConfigureAwait(false);
            if (!string.Equals(redacted, exception.Message, StringComparison.Ordinal))
            {
                throw new NodeFailedException(code, redacted);
            }

            throw;
        }

        if (outcome.Error is { } handled)
        {
            await context.AddEventAsync(new NodeFailedEvent(NodeId, CodeOf(handled), environment.Redact(handled.Message), _timeProvider.GetElapsedTime(started), Handled: true), cancellationToken).ConfigureAwait(false);
        }

        if (outcome.Result.Outputs is { ValueKind: not JsonValueKind.Undefined } outputs)
        {
            await variables.SetOutputsAsync(NodeId, environment.Redact(outputs), cancellationToken).ConfigureAwait(false);
        }

        await context.AddEventAsync(new NodeCompletedEvent(NodeId, outcome.Result.Port, _timeProvider.GetElapsedTime(started)), cancellationToken).ConfigureAwait(false);
        await context.SendMessageAsync(new NodeActivation(NodeId, outcome.Result.Port, step), targetId: null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The node's work. It returns the port to continue on and the outputs to write.</summary>
    protected abstract ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken);

    /// <summary>The output types the node yields; none unless it is one the workflow takes its output from.</summary>
    protected virtual IEnumerable<Type> YieldedTypes => [];

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>().YieldsOutputTypes(YieldedTypes);
}

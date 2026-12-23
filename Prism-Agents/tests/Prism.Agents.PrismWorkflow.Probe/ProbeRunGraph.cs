using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow.Probe;

/// <summary>How the turn asks for the approval of a tool call.</summary>
public enum ApprovalShape
{
    /// <summary>
    /// Design 08 §4.2 as written on 2026-12-22: the turn raises each approval with <c>IApprovalCoordinator.RaiseAsync</c> and sends a
    /// signal to the request port <c>decisions</c>; the run parks; after the decision it parks again on the request, and the decision
    /// bridge (<see cref="DecisionBridge"/>) answers the request.
    /// </summary>
    Port,

    /// <summary>
    /// Prism AI Workflow's approval raised from inside a node (its FL-4), which design 08 §4.2 now uses: the turn raises each approval as
    /// raised by the node, with the request id as its idempotency key (<see cref="NodeRaise"/>), the run parks, and the turn is delivered its
    /// message again with the outcomes once every approval is settled. No request port is on the path.
    /// </summary>
    Node
}

/// <summary>How the port shape raises: as the design wrote it, or with the idempotency key that Prism AI Workflow now accepts.</summary>
public enum PortRaise
{
    /// <summary>Design 08 §4.2: before it raises, the turn looks for an approval of the instance whose view carries the request id (N17).</summary>
    AdoptByView,

    /// <summary>A plain raise: what the engine does without the host's lookup.</summary>
    Plain,

    /// <summary>A raise with <c>ApprovalRaiseOptions.IdempotencyKey</c> set to the request id.</summary>
    Keyed
}

/// <summary>How the node shape asks for the approvals of a step.</summary>
public enum NodeRaise
{
    /// <summary>
    /// Raises every approval of the step with <c>IApprovalCoordinator.RaiseAsync</c> (an idempotency key, <c>RaisedByNode</c>), then halts
    /// once if any is pending; on the delivery after the wake, the raises return the settled approvals and <c>GetOutcomeAsync</c> their outcomes.
    /// </summary>
    Batched,

    /// <summary><c>HostExecutor.RequestApprovalAsync</c> once per call, as its documentation shows.</summary>
    Helper
}

public enum TurnSignalKind { Advance, Decisions, Input, Decided, Answered, Finished }

/// <summary>The one message type of every edge of the run graph (design 08 §3.3).</summary>
public sealed record TurnSignal(TurnSignalKind Kind, RunCursor Cursor, IReadOnlyList<string> ApprovalIds, string? InputRequestId, string? InputAnswer = null);

/// <summary>The run's context: what the instance is started with.</summary>
public sealed record ProbeContext(string RunId);

/// <summary>The run's result: the step it finished at.</summary>
public sealed record ProbeOutcome(int Steps);

/// <summary>The message type of a tool's gate declaration. No message is ever sent to one.</summary>
public sealed record ToolPolicySubject(string Tool);

/// <summary>
/// What the approver is shown, as Prism AI Workflow stores it (design 08 §4.2): the request id, the run, the tool and a SHA-256 of the
/// arguments. <see cref="Arguments"/> is set only when a probe case puts the arguments in to see where they travel.
/// </summary>
public sealed record ApprovalRequestView(string RequestId, string Run, string Tool, string ArgumentsSha256, string? Arguments = null);

/// <summary>The options of one probe graph. Each case builds its own, under its own workflow name.</summary>
public sealed record ProbeGraphOptions
{
    public required string Name { get; init; }

    public ApprovalShape Shape { get; init; } = ApprovalShape.Node;

    public PortRaise PortRaise { get; init; } = PortRaise.AdoptByView;

    public NodeRaise NodeRaise { get; init; } = NodeRaise.Batched;

    /// <summary>The rejection action the port shape puts on its gates; the node shape's approvals always return to the node.</summary>
    public RejectionAction PortOnRejection { get; init; } = RejectionAction.DeadStop;

    /// <summary>The author's rule per tool, as the declared gate of <c>Gate&lt;ToolPolicySubject&gt;("tool:&lt;name&gt;")</c>.</summary>
    public IReadOnlyDictionary<string, ApprovalGate> Tools { get; init; } = new Dictionary<string, ApprovalGate>();

    /// <summary>Bind the turn with <c>UngatedNode</c> (Prism AI Workflow's FL-11); false binds it with <c>Node</c>, as design 08 §3.3 does.</summary>
    public bool UngatedTurn { get; init; } = true;

    /// <summary>Put the full arguments into the view (a probe case only: the design keeps them out).</summary>
    public bool ViewCarriesArguments { get; init; }

    /// <summary>The node shape's idempotency key; null derives it from the request id.</summary>
    public Func<PendingRequest, string>? NodeKey { get; init; }

    /// <summary>The turn emits <c>llm.delta</c> (transient), <c>llm.completed</c> and <c>custom.step.completed</c> as design 08 §3.6 says.</summary>
    public bool EmitTelemetry { get; init; }

    /// <summary>Called by the turn between raising its approvals and returning (a case interferes here).</summary>
    public Func<HostExecutorRuntime, IReadOnlyList<ApprovalRequest>, CancellationToken, Task>? AfterRaise { get; init; }
}

/// <summary>
/// The smallest graph with the shape of design 08 §3.3: <c>start</c>, a <c>turn</c> that advances one step per superstep and loops on
/// itself, the request ports it parks on, <c>finish</c>, and one gate declaration per tool that no edge leads to.
/// </summary>
public sealed class ProbeRunGraph(ProbeGraphOptions options) : IWorkflowDefinition<ProbeContext, ProbeOutcome>
{
    public const string Version1 = "1.0.0";

    public ProbeGraphOptions Options { get; } = options;

    public string Name => Options.Name;

    public string Version => Version1;

    /// <summary>Design 08 §3.7: dead-stop on <see cref="WorkflowDeadStopException"/>, retry everything else, never throw.</summary>
    public FailureDisposition Classify(WorkflowFailure failure)
        => failure?.Exception is WorkflowDeadStopException ? FailureDisposition.DeadStop : FailureDisposition.Retry;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ExecutorBinding start = context.UngatedNode(new RunStartExecutor());
        var turnExecutor = new AgentTurnExecutor(this);
        ExecutorBinding turn = Options.UngatedTurn ? context.UngatedNode(turnExecutor) : context.Node(turnExecutor);
        ExecutorBinding finish = context.UngatedNode(new RunFinishExecutor());
        ExecutorBinding input = context.RawNode(RequestPort.Create<TurnSignal, TurnSignal>("input"));

        // The gate declarations: listed by the node-configuration interface, never sent a message (design 08 §4.5).
        foreach ((string tool, ApprovalGate declared) in Options.Tools)
        {
            context.Gate<ToolPolicySubject>("tool:" + tool, gate => Declare(gate, declared));
        }

        WorkflowBuilder builder = new WorkflowBuilder(start)
            .AddEdge(start, turn)
            .AddEdge<TurnSignal>(turn, turn, s => s is { Kind: TurnSignalKind.Advance })
            .AddEdge<TurnSignal>(turn, input, s => s is { Kind: TurnSignalKind.Input })
            .AddEdge(input, turn)
            .AddEdge<TurnSignal>(turn, finish, s => s is { Kind: TurnSignalKind.Finished });

        if (Options.Shape == ApprovalShape.Port)
        {
            ExecutorBinding decisions = context.RawNode(RequestPort.Create<TurnSignal, TurnSignal>("decisions"));
            builder = builder.AddEdge<TurnSignal>(turn, decisions, s => s is { Kind: TurnSignalKind.Decisions }).AddEdge(decisions, turn);
        }

        return ValueTask.FromResult(builder.WithOutputFrom(finish).Build());
    }

    private static void Declare(ApprovalGateBuilder gate, ApprovalGate declared)
    {
        gate.Mode(declared.Mode).RequireApprovers(declared.RequiredApprovers).ExpiresAfter(declared.Expiry)
            .OnExpiry(declared.OnExpiry, [.. declared.EscalationAssignees]).AllowModification(declared.AllowModification)
            .RequireSegregationOfDuties(declared.RequireSegregationOfDuties).Locked(declared.Locked).OnRejection(declared.OnRejection);
        if (declared.Assignees.Count > 0)
        {
            gate.AssignTo([.. declared.Assignees]);
        }

        if (declared.Reason is { } reason)
        {
            gate.Reason(reason);
        }
    }

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>The process a replica stands for: its name, for the journal and for which process stored what.</summary>
public sealed record ProbeProcess(string Name);

internal sealed class RunStartExecutor() : HostExecutor<ProbeContext, TurnSignal>("start")
{
    protected override ValueTask<TurnSignal> ExecuteCoreAsync(ProbeContext input, IWorkflowContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(new TurnSignal(TurnSignalKind.Advance, new RunCursor(input.RunId, Runtime.TenantId ?? "unknown", 1), [], null));
}

internal sealed class RunFinishExecutor() : HostExecutor<TurnSignal, ProbeOutcome>("finish")
{
    protected override ValueTask<ProbeOutcome> ExecuteCoreAsync(TurnSignal input, IWorkflowContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(new ProbeOutcome(input.Cursor.Step));
}

/// <summary>The turn: calls the stepper once and maps its outcome to the next signal (design 08 §3.3).</summary>
internal sealed class AgentTurnExecutor(ProbeRunGraph graph) : HostExecutor<TurnSignal, TurnSignal>("turn")
{
    private ProbeGraphOptions GraphOptions => graph.Options;

    protected override async ValueTask<TurnSignal> ExecuteCoreAsync(TurnSignal input, IWorkflowContext context, CancellationToken cancellationToken)
    {
        IServiceProvider services = Runtime.Services ?? throw new InvalidOperationException("The turn runs attached to a host.");
        ProbeStepper stepper = services.GetRequiredService<ProbeStepper>();
        string host = services.GetRequiredService<ProbeProcess>().Name;
        Dictionary<string, ApprovalGate> gates = await EffectiveGatesAsync(services, cancellationToken);
        ApprovalGate Gate(string tool) => gates.GetValueOrDefault(tool) ?? ApprovalGate.Autonomous;

        if (GraphOptions.EmitTelemetry && Runtime.Notify is { } notify)
        {
            await notify.EmitReservedAsync(WorkflowEventTypes.LlmDelta, new { executorId = Id, delta = $"step {input.Cursor.Step}" }, transient: true, cancellationToken);
            await notify.EmitReservedAsync(WorkflowEventTypes.LlmCompleted, new
            {
                executorId = Id,
                model = "scripted",
                inputTokens = 10,
                outputTokens = 5,
                costUsd = 0.0001m,
                latencyMs = 1,
                finishReason = "stop"
            }, transient: false, cancellationToken);
            await notify.NotifyAsync("step.completed", new { step = input.Cursor.Step }, cancellationToken);
        }

        IReadOnlyList<RequestAnswer> answers = input.Kind switch
        {
            TurnSignalKind.Decided => await DecisionsAsync(services, input.ApprovalIds, cancellationToken),
            TurnSignalKind.Answered => [new RequestAnswer(input.InputRequestId!, ApprovalState.Approved, "user", input.InputAnswer, null)],
            _ => []
        };

        StepOutcome outcome = await stepper.AdvanceAsync(input.Cursor, new ProbeSegment(host, answers, Gate), cancellationToken);
        while (true)
        {
            switch (outcome)
            {
                case StepOutcome.Continue next:
                    return new TurnSignal(TurnSignalKind.Advance, next.Next, [], null);

                case StepOutcome.Finished { Failed: true } failed:
                    throw new WorkflowDeadStopException(failed.Reason ?? "the run failed", failed.Reason);

                case StepOutcome.Finished:
                    return new TurnSignal(TurnSignalKind.Finished, input.Cursor, [], null);

                case StepOutcome.Suspend suspend:
                    // Design 08 §3.3: the turn suspends its own instance as its last act.
                    await services.GetRequiredService<IInstanceControl>()
                        .SuspendAsync(Runtime.InstanceId, suspend.Reason, null, Runtime.TenantId, cancellationToken);
                    return new TurnSignal(TurnSignalKind.Advance, suspend.Resume, [], null);

                case StepOutcome.Wait { Requests: [{ IsInput: true } question] } wait:
                    return new TurnSignal(TurnSignalKind.Input, wait.Resume, [], question.RequestId);

                case StepOutcome.Wait wait when GraphOptions.Shape == ApprovalShape.Port:
                    {
                        var raised = new List<ApprovalRequest>();
                        foreach (PendingRequest request in wait.Requests)
                        {
                            raised.Add(await RaiseForPortAsync(services, request, Gate(request.Tool), cancellationToken));
                        }

                        if (GraphOptions.AfterRaise is { } afterRaise)
                        {
                            await afterRaise(Runtime, raised, cancellationToken);
                        }

                        return new TurnSignal(TurnSignalKind.Decisions, wait.Resume, [.. raised.Select(a => a.ApprovalId)], null);
                    }

                case StepOutcome.Wait wait when GraphOptions.NodeRaise == NodeRaise.Helper:
                    {
                        var outcomes = new List<(PendingRequest Request, ApprovalOutcome? Outcome)>();
                        foreach (PendingRequest request in wait.Requests)
                        {
                            string key = GraphOptions.NodeKey?.Invoke(request) ?? request.RequestId;
                            outcomes.Add((request, await RequestApprovalAsync(context, request.Subject, Gate(request.Tool), View(request), key, cancellationToken)));
                        }

                        if (outcomes.Any(o => o.Outcome is null))
                        {
                            if (GraphOptions.AfterRaise is { } afterRaise)
                            {
                                IApprovalStore approvals = services.GetRequiredService<IApprovalStore>();
                                await afterRaise(Runtime, [.. (await approvals.ListForInstanceAsync(Runtime.InstanceId, cancellationToken))
                                .Where(a => a.RaisedByNode && a.State == ApprovalState.Pending)], cancellationToken);
                            }

                            return null!;   // parked: delivered this message again once every approval is settled
                        }

                        answers = [.. outcomes.Select(o => Answer(o.Request.RequestId, o.Outcome!))];
                        outcome = await stepper.AdvanceAsync(input.Cursor, new ProbeSegment(host, answers, Gate), cancellationToken);
                        break;
                    }

                case StepOutcome.Wait wait:
                    {
                        // Every approval of the step is raised before the run is asked to halt: once it is, the run may park while this node still runs.
                        IApprovalCoordinator coordinator = Runtime.Approvals!;
                        var raised = new List<(PendingRequest Request, ApprovalRequest Approval)>();
                        foreach (PendingRequest request in wait.Requests)
                        {
                            string key = GraphOptions.NodeKey?.Invoke(request) ?? request.RequestId;
                            raised.Add((request, await coordinator.RaiseAsync(Runtime.InstanceId, request.Subject, Gate(request.Tool), View(request), Runtime.CurrentSuperstep,
                                new ApprovalRaiseOptions { IdempotencyKey = key, RaisedByNode = true }, cancellationToken)));
                        }

                        if (raised.Any(r => r.Approval.State == ApprovalState.Pending))
                        {
                            if (GraphOptions.AfterRaise is { } afterRaise)
                            {
                                await afterRaise(Runtime, [.. raised.Where(r => r.Approval.State == ApprovalState.Pending).Select(r => r.Approval)], cancellationToken);
                            }

                            await context.RequestHaltAsync();
                            return null!;   // parked: delivered this message again once every approval is settled
                        }

                        var settled = new List<RequestAnswer>();
                        foreach ((PendingRequest request, ApprovalRequest approval) in raised)
                        {
                            ApprovalOutcome result = await coordinator.GetOutcomeAsync(approval.ApprovalId, cancellationToken)
                                ?? throw new InvalidOperationException($"Approval {approval.ApprovalId} is settled but has no outcome.");
                            settled.Add(Answer(request.RequestId, result));
                        }

                        answers = settled;
                        outcome = await stepper.AdvanceAsync(input.Cursor, new ProbeSegment(host, answers, Gate), cancellationToken);
                        break;
                    }

                default:
                    throw new InvalidOperationException($"Unexpected outcome {outcome}.");
            }
        }
    }

    private object View(PendingRequest request)
        => new ApprovalRequestView(request.RequestId, Runtime.InstanceId, request.Tool, ProbeRunGraph.Sha256(request.ArgumentsJson),
            GraphOptions.ViewCarriesArguments ? request.ArgumentsJson : null);

    private async Task<ApprovalRequest> RaiseForPortAsync(IServiceProvider services, PendingRequest request, ApprovalGate gate, CancellationToken cancellationToken)
    {
        IApprovalCoordinator coordinator = Runtime.Approvals!;
        gate = gate with { OnRejection = GraphOptions.PortOnRejection };
        if (GraphOptions.PortRaise == PortRaise.AdoptByView)
        {
            IApprovalStore approvals = services.GetRequiredService<IApprovalStore>();
            ApprovalRequest? earlier = (await approvals.ListForInstanceAsync(Runtime.InstanceId, cancellationToken))
                .FirstOrDefault(a => RequestIdOf(a) == request.RequestId);
            if (earlier is not null)
            {
                return earlier;
            }
        }

        return GraphOptions.PortRaise == PortRaise.Keyed
            ? await coordinator.RaiseAsync(Runtime.InstanceId, request.Subject, gate, View(request), Runtime.CurrentSuperstep,
                new ApprovalRaiseOptions { IdempotencyKey = request.RequestId }, cancellationToken)
            : await coordinator.RaiseAsync(Runtime.InstanceId, request.Subject, gate, View(request), Runtime.CurrentSuperstep, cancellationToken);
    }

    /// <summary>The decisions of a round, read from the approval store as the segment's answers (design 08 §4.2, step 6).</summary>
    private static async Task<IReadOnlyList<RequestAnswer>> DecisionsAsync(IServiceProvider services, IReadOnlyList<string> approvalIds, CancellationToken cancellationToken)
    {
        IApprovalStore approvals = services.GetRequiredService<IApprovalStore>();
        var answers = new List<RequestAnswer>();
        foreach (string id in approvalIds)
        {
            ApprovalRequest approval = (await approvals.GetAsync(id, cancellationToken))!;
            ApprovalOutcome outcome = ApprovalCoordinator.OutcomeOf(approval, await approvals.GetDecisionsAsync(id, cancellationToken));
            answers.Add(Answer(RequestIdOf(approval)!, outcome));
        }

        return answers;
    }

    private static RequestAnswer Answer(string requestId, ApprovalOutcome outcome)
        => new(requestId, outcome.State, outcome.DeciderId, outcome.Reason, outcome.ModifiedInputJson);

    public static string? RequestIdOf(ApprovalRequest approval)
        => approval.ProposedInputJson is { } json && JsonElement.Parse(json).TryGetProperty(nameof(ApprovalRequestView.RequestId), out JsonElement id)
            ? id.GetString()
            : null;

    /// <summary>
    /// The gate that applies to each tool for this instance (design 08 §4.5): the stored policy for the instance, the tenant or the host,
    /// reconciled with the author's declared gate; without a stored policy, the author's rule.
    /// </summary>
    private async Task<Dictionary<string, ApprovalGate>> EffectiveGatesAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        IGatePolicyStore policies = services.GetRequiredService<IGatePolicyStore>();
        var gates = new Dictionary<string, ApprovalGate>(StringComparer.Ordinal);
        foreach ((string tool, ApprovalGate declared) in GraphOptions.Tools)
        {
            ApprovalGate? stored = await policies.FindAsync(Runtime.TenantId, graph.Name, graph.Version, "tool:" + tool, Runtime.InstanceId, cancellationToken);
            gates[tool] = stored is null ? declared : GatePolicyRules.Reconcile(declared, stored);
        }

        return gates;
    }
}

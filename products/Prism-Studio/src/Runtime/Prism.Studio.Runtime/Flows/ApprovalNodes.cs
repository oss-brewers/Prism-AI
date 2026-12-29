using System.Globalization;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Prism.Workflows.Abstractions;

namespace Prism.Studio.Runtime.Flows;

/// <summary>What an approval node puts before its approvers: the question and its details, rendered for the activation (T7.4). An approver may
/// change the details where the node allows it.</summary>
/// <param name="Title">What is asked.</param>
/// <param name="Details">The details.</param>
public sealed record ApprovalProposal(string Title, string? Details);

/// <summary>What the approvers decided (T7.4).</summary>
/// <param name="Decision"><c>approved</c>, <c>rejected</c> or <c>expired</c>.</param>
/// <param name="DecidedBy">Who decided; for an expiry, the system principal that applied it.</param>
/// <param name="Comment">The decider's comment.</param>
/// <param name="Modified">The details as an approver changed them; null when no one did.</param>
public sealed record ApprovalVerdict(string Decision, string? DecidedBy, string? Comment, string? Modified);

/// <summary>
/// The approval node (T7.4; L05, sections 4.1 and 6): a gate of Prism AI Workflow. Its own executor renders the question and the details and
/// hands them, as an <see cref="ApprovalProposal"/>, to its decision executor, which the node's gate holds until the approvers decide (the
/// instance parks without a lease, in the same queue as every gate); the decision comes back as an <see cref="ApprovalVerdict"/>, and the node
/// takes the port <c>approved</c>, <c>rejected</c> or <c>expired</c> and writes <c>decision</c>, <c>decidedBy</c>, <c>comment</c> and
/// <c>modified</c>. A rejection, or an expiry that rejects, ends the run instead where the node's <c>onRejection</c> is <c>end</c>.
/// </summary>
public sealed class ApprovalNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "approval";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new ApprovalNodeExecutor(executorId, node, services);
}

/// <summary>The executor of an approval node: see <see cref="ApprovalNodeFactory"/>.</summary>
public sealed class ApprovalNodeExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
{
    /// <summary>The code of an approval that expired where the node's <c>onExpiry</c> is <c>fail</c>.</summary>
    public const string ExpiredCode = "approval.expired";

    /// <inheritdoc />
    protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        var proposal = new ApprovalProposal(AgentNodeConfig.Text(execution.Inputs, "title") ?? string.Empty, AgentNodeConfig.Text(execution.Inputs, "details"));
        return execution.AwaitReplyAsync(proposal, ApprovalNodeCompiler.DecisionId(NodeId), cancellationToken);
    }

    /// <inheritdoc />
    protected override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
    {
        var verdict = reply.Deserialize<ApprovalVerdict>(JsonSerializerOptions.Web) ?? new ApprovalVerdict("approved", null, null, null);
        if (verdict.Decision == "expired" && AgentNodeConfig.Text(execution.Inputs, "onExpiry") == "fail")
        {
            throw new NodeFailedException(ExpiredCode, $"No one decided the approval '{NodeId}' in time.");
        }

        var outputs = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["decision"] = verdict.Decision,
            ["decidedBy"] = verdict.DecidedBy,
            ["comment"] = verdict.Comment,
            ["modified"] = verdict.Modified,
        };
        return ValueTask.FromResult(new NodeResult(verdict.Decision) { Outputs = JsonSerializer.SerializeToElement(outputs) });
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder)
            .ConfigureRoutes(routes => routes.AddHandler<ApprovalVerdict>((verdict, context, ct) => ResumeWithAsync(JsonSerializer.SerializeToElement(verdict, JsonSerializerOptions.Web), context, ct)))
            .SendsMessage<ApprovalProposal>();
}

/// <summary>The executor the approval node's gate holds: when it runs, the approvers have decided, and it sends the decision to the node. On a
/// workflow without Prism AI Workflow, where nothing gates it, it approves.</summary>
/// <param name="id">Its id, <c>approval:&lt;node&gt;:decision</c>.</param>
/// <param name="node">The node's own executor, to which it answers.</param>
public sealed class ApprovalDecisionExecutor(string id, string node) : Executor<ApprovalProposal>(id), IResettableExecutor
{
    /// <summary>The verdict of an outcome of Prism AI Workflow's gate on a proposal.</summary>
    public static ApprovalVerdict VerdictOf(ApprovalOutcome? outcome, ApprovalProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (outcome is null)
        {
            return new ApprovalVerdict("approved", null, null, null);
        }

        var decision = outcome.State switch
        {
            ApprovalState.Approved => "approved",
            ApprovalState.Expired => "expired",
            _ => "rejected",
        };
        var proposed = outcome.ProposedInputJson is { } json ? JsonSerializer.Deserialize<ApprovalProposal>(json, JsonSerializerOptions.Web) ?? proposal : proposal;
        return new ApprovalVerdict(decision, outcome.DeciderId, outcome.Reason, Modified(outcome.ModifiedInputJson, proposed));
    }

    /// <inheritdoc />
    public override ValueTask HandleAsync(ApprovalProposal message, IWorkflowContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.SendMessageAsync(VerdictOf(ApprovalContext.Current, message), node, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask ResetAsync() => ValueTask.CompletedTask;

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<ApprovalVerdict>();

    // The details an approver changed: the amended proposal's details, where they differ from those proposed. The executor already receives the
    // amended proposal, so the comparison is with the one the approval was raised over.
    private static string? Modified(string? amended, ApprovalProposal proposal)
    {
        if (amended is null)
        {
            return null;
        }

        var changed = JsonSerializer.Deserialize<ApprovalProposal>(amended, JsonSerializerOptions.Web);
        return changed?.Details is { } details && !string.Equals(details, proposal.Details, StringComparison.Ordinal) ? details : null;
    }
}

/// <summary>
/// Compiles an approval node (T7.4; L05, section 4.1): its decision executor, <c>approval:&lt;node&gt;:decision</c>, behind a gate of Prism AI
/// Workflow made from the node's configuration (assignees as Prism AI Workflow names them: a person by subject, a group as <c>group:</c>; the
/// approvals needed; the expiry and what it does; what a rejection does; whether an approver may change the details), locked, so that a
/// tenant's policy cannot take the person out of it.
/// </summary>
public sealed class ApprovalNodeCompiler : IContainerNodeCompiler
{
    /// <summary>How long an approval waits unless the node says.</summary>
    public static readonly TimeSpan DefaultExpiry = TimeSpan.FromHours(24);

    /// <inheritdoc />
    public string TypeId => ApprovalNodeFactory.TypeIdValue;

    /// <summary>The id of the decision executor of a node of a type that waits for approval: <c>&lt;type&gt;:&lt;node&gt;:decision</c>.</summary>
    public static string DecisionId(string nodeId, string typeId = ApprovalNodeFactory.TypeIdValue) => $"{typeId}:{nodeId}:decision";

    /// <summary>An assignee of the node as Prism AI Workflow names it: a person, <c>user:&lt;id&gt;</c>, is already the subject Studio gives the
    /// component (the decider's <c>sub</c>), and stays as it is; <c>role:</c> is the group of the role's members, <c>group:role:&lt;role&gt;</c>, which
    /// a member's caller carries (<see cref="Kernel.WorkspaceRoles.ToComponentAssignee"/>); <c>group:</c> and anything else are as written.</summary>
    public static string Assignee(string assignee)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assignee);
        return Kernel.WorkspaceRoles.ToComponentAssignee(assignee);
    }

    /// <summary>The gate of an approval node's configuration.</summary>
    public static void Configure(ApprovalGateBuilder gate, string nodeId, JsonElement config)
    {
        ArgumentNullException.ThrowIfNull(gate);
        var assignees = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("assignees", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String && a.GetString()!.Length > 0).Select(a => Assignee(a.GetString()!)).ToArray()
            : [];
        var expiry = AgentNodeConfig.Text(config, "expiresAfter") is { } text && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var after) && after > TimeSpan.Zero
            ? after
            : DefaultExpiry;
        gate.Mode(ExecutionMode.RequireApproval)
            .Reason($"The flow's approval step '{nodeId}'.")
            .AssignTo(assignees)
            .RequireApprovers(Math.Max(1, NodeCodes.Integer(config, "required", 1)))
            .ExpiresAfter(expiry)
            // Prism AI Workflow's Reject on expiry is a rejection; its DeadStop, handed to the node, is an expiry, which the node takes to its port
            // expired, or fails on where onExpiry is fail.
            .OnExpiry(AgentNodeConfig.Text(config, "onExpiry") == "approve" ? ExpiryAction.AutoApprove : ExpiryAction.DeadStop)
            .OnRejection(AgentNodeConfig.Text(config, "onRejection") == "end" ? RejectionAction.DeadStop : RejectionAction.ReturnToNode)
            .AllowModification(config.ValueKind == JsonValueKind.Object && config.TryGetProperty("allowModification", out var allow) && allow.ValueKind == JsonValueKind.True)
            .Locked();
    }

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        var decision = new ApprovalDecisionExecutor(DecisionId(compilation.Node.Id), compilation.Executor.Id);
        var binding = compilation.Attacher is HostAttacher host
            ? host.Context.Node(decision, gate => Configure(gate, compilation.Node.Id, compilation.Node.Config))
            : compilation.Attach(decision);
        compilation.Builder.BindExecutor(binding);
        compilation.Builder.AddEdge<ApprovalProposal>(compilation.Executor, binding, proposal => proposal is not null);
        compilation.Builder.AddEdge<ApprovalVerdict>(binding, compilation.Executor, verdict => verdict is not null);
        return new ContainerBinding(compilation.Executor, compilation.Executor);
    }
}

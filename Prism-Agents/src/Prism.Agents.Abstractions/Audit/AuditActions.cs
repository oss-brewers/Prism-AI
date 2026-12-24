namespace Prism.Agents.Audit;

/// <summary>The audited actions of design 09, section 8.1 (SEC-7), by the name a record carries in <c>Action</c>. Every action that Prism-Agents
/// performs and the design marks as audited is one of these; <c>AuditCoverageTests</c> reads the design's table and fails when the two differ.</summary>
public static class AuditActions
{
    /// <summary>A tool call ran, with its result: written by the step journal with the result (T4). Target: the tool.</summary>
    public const string ToolCall = "tool.call";

    /// <summary>Screening denied a call. Target: the tool, with the code of the refusal.</summary>
    public const string ToolDenied = "tool.denied";

    /// <summary>An approval was requested. Target: the approval.</summary>
    public const string ApprovalRequested = "approval.requested";

    /// <summary>An approval was decided. Target: the approval.</summary>
    public const string ApprovalDecision = "approval.decision";

    /// <summary>A decision on an approval was refused. Target: the approval.</summary>
    public const string ApprovalDecisionRefused = "approval.decision_refused";

    /// <summary>An approval's time passed and it was offered to its escalation approvers as well (HIL-8; WP-4.8). Target: the approval.</summary>
    public const string ApprovalEscalated = "approval.escalated";

    /// <summary>A guardrail gave its verdict. Target: the guardrail, with the stage and the verdict.</summary>
    public const string GuardrailVerdict = "guardrail.verdict";

    /// <summary>Code ran in a sandbox. Target: the sandbox.</summary>
    public const string SandboxExecution = "sandbox.execution";

    /// <summary>Knowledge was retrieved through Prism-RAG. Target: the datasets.</summary>
    public const string KnowledgeRetrieve = "knowledge.retrieve";

    /// <summary>The outbound guard refused a destination. Target: the destination's host.</summary>
    public const string OutboundBlocked = "outbound.blocked";

    /// <summary>A tenant's settings changed. Target: the tenant, with the names of the changed fields.</summary>
    public const string SettingsChange = "settings.change";

    /// <summary>A tenant's approval overrides or guardrail policy changed. Target: the tenant.</summary>
    public const string PolicyChange = "policy.change";

    /// <summary>A tenant's approval policy could not be read, so the call was made to wait for approval (design 08, section 4.5; WP-4.9). Target:
    /// the tool.</summary>
    public const string PolicyUnavailable = "policy.unavailable";

    /// <summary>A tenant's quotas changed. Target: the tenant.</summary>
    public const string QuotaChange = "quota.change";

    /// <summary>A tenant was created. Target: the tenant.</summary>
    public const string TenantCreate = "tenant.create";

    /// <summary>A tenant was suspended. Target: the tenant.</summary>
    public const string TenantSuspend = "tenant.suspend";

    /// <summary>A tenant was resumed. Target: the tenant.</summary>
    public const string TenantResume = "tenant.resume";

    /// <summary>A tenant was deleted. Target: the tenant.</summary>
    public const string TenantDelete = "tenant.delete";

    /// <summary>A tenant was exported. Target: the tenant.</summary>
    public const string TenantExport = "tenant.export";

    /// <summary>A run, a session or a user's data was deleted. Target: the run, the session or the user.</summary>
    public const string DataDelete = "data.delete";

    /// <summary>A run was cancelled. Target: the run.</summary>
    public const string RunCancel = "run.cancel";

    /// <summary>A run was suspended. Target: the run.</summary>
    public const string RunSuspend = "run.suspend";

    /// <summary>A run was resumed. Target: the run.</summary>
    public const string RunResume = "run.resume";

    /// <summary>A range of the audit trail was exported. Target: the range.</summary>
    public const string AuditExport = "audit.export";

    /// <summary>A range of the audit trail was verified. Target: the range.</summary>
    public const string AuditVerify = "audit.verify";

    /// <summary>Runs were read across tenants. Target: the query.</summary>
    public const string RunsReadAllTenants = "runs.read_all_tenants";

    /// <summary>A step of a run was reconstructed, its content read (WP-8.3; design 11, section 6). Target: the run.</summary>
    public const string RunReconstruct = "run.reconstruct";

    /// <summary>An operation was refused for want of a permission. Target: the operation's resource.</summary>
    public const string AuthorizationRefused = "authorization.refused";

    /// <summary>A call whose tenant could not be resolved was refused, in the chain of <c>$system</c> (WP-3.3; design 09, section 1).</summary>
    public const string TenantUnresolved = "tenant.unresolved";

    /// <summary>Every action, in the order of design 09's table, with <see cref="TenantUnresolved"/> last.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        ToolCall, ToolDenied, ApprovalRequested, ApprovalDecision, ApprovalDecisionRefused, ApprovalEscalated, GuardrailVerdict, SandboxExecution, KnowledgeRetrieve,
        OutboundBlocked, SettingsChange, PolicyChange, PolicyUnavailable, QuotaChange, TenantCreate, TenantSuspend, TenantResume, TenantDelete, TenantExport, DataDelete,
        RunCancel, RunSuspend, RunResume, AuditExport, AuditVerify, RunsReadAllTenants, RunReconstruct, AuthorizationRefused, TenantUnresolved,
    ];
}

/// <summary>The outcomes an audit record states.</summary>
public static class AuditOutcomes
{
    /// <summary>The action was done.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>The action was attempted and failed.</summary>
    public const string Failed = "failed";

    /// <summary>The action was refused.</summary>
    public const string Denied = "denied";
}

/// <summary>The kinds of actor an audit record names (design 09, section 8.2).</summary>
public static class AuditActorKinds
{
    /// <summary>A person, through the host: a caller or an end user.</summary>
    public const string User = "user";

    /// <summary>An agent of a run.</summary>
    public const string Agent = "agent";

    /// <summary>A program acting with its own credentials, such as the command-line tool.</summary>
    public const string Service = "service";

    /// <summary>Prism-Agents itself.</summary>
    public const string System = "system";
}

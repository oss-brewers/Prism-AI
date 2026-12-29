using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Studio.Canvas;

namespace Prism.Studio.Planes;

/// <summary>Prism-Agents, as Studio reaches it (L01, section 7; L06, section 3.2).</summary>
public interface IAgentPlane : IPlane
{
    /// <summary>Creates the workspace's tenant when it does not exist.</summary>
    ValueTask EnsureTenantAsync(Principal by, CancellationToken ct);

    /// <summary>The tenant's settings and their version.</summary>
    ValueTask<Versioned<AgentTenantSettings>> GetTenantSettingsAsync(Principal by, CancellationToken ct);

    /// <summary>Writes the fields Studio projects, keeping every other field of the component's document.</summary>
    ValueTask<Versioned<AgentTenantSettings>> UpdateTenantSettingsAsync(Principal by, AgentTenantSettings settings, int expectedVersion, CancellationToken ct);

    /// <summary>Replaces the tenant's approval policy.</summary>
    ValueTask UpdateApprovalPolicyAsync(Principal by, AgentApprovalPolicy policy, CancellationToken ct);

    /// <summary>Starts a run of a published agent.</summary>
    ValueTask<AgentRunStarted> StartRunAsync(Principal by, AgentRunStart start, CancellationToken ct);

    /// <summary>A run's state; null when the workspace has no such run.</summary>
    ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct);

    /// <summary>A run's record as the component keeps it (T11.1): its tool calls with their arguments and results, the passages that reached the
    /// model with their scores, its error and its trace; null when the workspace has no such run. Arguments, results and messages are content.</summary>
    ValueTask<AgentRunRecord?> GetRunRecordAsync(Principal by, RunId run, CancellationToken ct);

    /// <summary>A run's events after a sequence, uninterpreted.</summary>
    IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree, CancellationToken ct);

    /// <summary>What a run waits for.</summary>
    ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct);

    /// <summary>Answers a question.</summary>
    ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement answer, CancellationToken ct);

    /// <summary>Decides an approval.</summary>
    ValueTask DecideAsync(Principal by, RunId run, string requestId, ApprovalDecision decision, CancellationToken ct);

    /// <summary>Cancels a run.</summary>
    ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct);

    /// <summary>Suspends a run.</summary>
    ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct);

    /// <summary>Resumes a suspended run.</summary>
    ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct);

    /// <summary>The workspace's pending approvals and questions.</summary>
    ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct);

    /// <summary>Writes an audit record; a null workspace writes to the system chain.</summary>
    ValueTask WriteAuditAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct);

    /// <summary>Reads audit records.</summary>
    ValueTask<AuditPage> QueryAuditAsync(Principal by, AuditQuery query, CancellationToken ct);

    /// <summary>Verifies the audit chain over a range.</summary>
    ValueTask<AuditVerification> VerifyAuditAsync(Principal by, AuditRange range, CancellationToken ct);

    /// <summary>Exports audit records.</summary>
    ValueTask ExportAuditAsync(Principal by, AuditRange range, Stream destination, CancellationToken ct);

    /// <summary>Deletes a session and its runs, as an operation.</summary>
    ValueTask<OperationRef> DeleteSessionAsync(Principal by, string agentSession, CancellationToken ct);

    /// <summary>Deletes a person's data, as an operation.</summary>
    ValueTask<OperationRef> DeleteUserDataAsync(Principal by, string subject, CancellationToken ct);

    /// <summary>Deletes the tenant, as an operation.</summary>
    ValueTask<OperationRef> DeleteTenantAsync(Principal by, CancellationToken ct);

    /// <summary>Suspends the tenant: new runs are refused, and its runs are suspended at their next step.</summary>
    ValueTask SuspendTenantAsync(Principal by, string reason, CancellationToken ct);

    /// <summary>Lifts the tenant's suspension and resumes its suspended runs.</summary>
    ValueTask ResumeTenantAsync(Principal by, CancellationToken ct);

    /// <summary>Where an operation of the tenant stands; null when it has none of that identifier.</summary>
    ValueTask<OperationRef?> GetOperationAsync(Principal by, string operation, CancellationToken ct);

    /// <summary>The isolation the sandbox provider gives; <c>studio.plane.unsupported</c> over HTTP.</summary>
    ValueTask<SandboxProbeResult> ProbeSandboxAsync(Principal by, Plans.SandboxPlan sandbox, CancellationToken ct);

    /// <summary>Runs code once in a sandbox of a profile; <c>studio.plane.unsupported</c> over HTTP.</summary>
    ValueTask<SandboxRunResult> RunInSandboxAsync(Principal by, Plans.SandboxPlan sandbox, SandboxRunRequest request, CancellationToken ct);

    /// <summary>Reads the tools an MCP server lists now, as the workspace's tenant and through Prism-Agents' MCP client and outbound guard, with the
    /// hash Prism-Agents compares a pin with (T8.3); <c>studio.plane.unsupported</c> where the runtime has no MCP client.</summary>
    ValueTask<McpToolList> ListMcpToolsAsync(Principal by, AgentMcpServer server, CancellationToken ct);
}

/// <summary>An event of a component, uninterpreted (L06, section 3.4).</summary>
/// <param name="Sequence">The event's sequence; null for a transient event.</param>
/// <param name="Type">The component's wire name.</param>
/// <param name="At">When it happened.</param>
/// <param name="Payload">The event, as the component writes it.</param>
public sealed record ComponentEvent(long? Sequence, string Type, DateTimeOffset At, JsonElement Payload)
{
    /// <summary>The run it belongs to, which is a child's in a tree.</summary>
    public RunId? Run { get; init; }
}

/// <summary>What kind of thing waits for a person.</summary>
public enum PendingKind
{
    /// <summary>An approval of a tool call.</summary>
    ToolApproval,

    /// <summary>An approval step of a flow.</summary>
    StepApproval,

    /// <summary>A question.</summary>
    Question,
}

/// <summary>Something a run waits for.</summary>
public sealed record PendingItem(string Id, PendingKind Kind, RunId Run, string Component)
{
    /// <summary>The node, for a flow.</summary>
    public string? NodeId { get; init; }

    /// <summary>What is asked, as the component describes it.</summary>
    public JsonElement Request { get; init; }

    /// <summary>Who may decide.</summary>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>When it was raised.</summary>
    public DateTimeOffset RaisedAt { get; init; }

    /// <summary>When it expires.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>What happens on expiry.</summary>
    public string? OnExpiry { get; init; }

    /// <summary>The policy that asked.</summary>
    public string? Policy { get; init; }

    /// <summary>How many must approve it (T11.2).</summary>
    public int RequiredApprovers { get; init; } = 1;

    /// <summary>The subject who may not decide it, as the one who asked, where the rule that a requester does not approve their own request applies
    /// (T11.2).</summary>
    public string? SeparateFrom { get; init; }
}

/// <summary>The fields of Prism-Agents' tenant settings that Studio projects (L06, sections 3.2 and 5).</summary>
public sealed record AgentTenantSettings
{
    /// <summary>The ceiling of every run's limits.</summary>
    public LimitSettings? LimitCeiling { get; init; }

    /// <summary>What tools may be used.</summary>
    public AgentToolPolicy Tools { get; init; } = new();

    /// <summary>Whether content is kept with runs.</summary>
    public bool CaptureContent { get; init; }

    /// <summary>The sandbox ceiling.</summary>
    public AgentSandboxPolicy Sandbox { get; init; } = new();

    /// <summary>How long runs and sessions are kept.</summary>
    public AgentRetention Retention { get; init; } = new();

    /// <summary>The approval policy.</summary>
    public AgentApprovalPolicy Approvals { get; init; } = new();

    /// <summary>The Prism-RAG connection of the tenant.</summary>
    public AgentPrismRagSettings PrismRag { get; init; } = new();

    /// <summary>Whether a run's input may name a file by address.</summary>
    public bool AllowUriInput { get; init; }
}

/// <summary>What tools a tenant may use.</summary>
public sealed record AgentToolPolicy
{
    /// <summary>The tools allowed by name; null for all.</summary>
    public IReadOnlyList<string>? Allowed { get; init; }

    /// <summary>The highest risk allowed: <c>ReadOnly</c>, <c>StateChanging</c> or <c>Destructive</c>.</summary>
    public string MaxRisk { get; init; } = "Destructive";

    /// <summary>The hosted tools enabled.</summary>
    public IReadOnlyList<string> HostedTools { get; init; } = [];

    /// <summary>The MCP servers registered for the tenant.</summary>
    public IReadOnlyList<AgentMcpServer> McpServers { get; init; } = [];

    /// <summary>The hosts <c>http_fetch</c> may reach; null for any public one.</summary>
    public IReadOnlyList<string>? HttpFetchHosts { get; init; }
}

/// <summary>An MCP server of a tenant.</summary>
public sealed record AgentMcpServer(string Name, Uri Url)
{
    /// <summary>Headers, each holding the name of a secret.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>The risk of a tool without its own.</summary>
    public string DefaultRisk { get; init; } = "Destructive";

    /// <summary>The tools allowed; null for all.</summary>
    public IReadOnlyList<string>? AllowedTools { get; init; }

    /// <summary>The hash of the accepted tool list.</summary>
    public string? PinnedToolsHash { get; init; }
}

/// <summary>The sandbox ceiling of a tenant.</summary>
public sealed record AgentSandboxPolicy
{
    /// <summary>The least isolation: <c>SharedKernel</c>, <c>UserSpaceKernel</c> or <c>VirtualMachine</c>.</summary>
    public string? MinimumIsolation { get; init; }

    /// <summary>Processors.</summary>
    public double? Processors { get; init; }

    /// <summary>Memory.</summary>
    public long? MemoryBytes { get; init; }

    /// <summary>Wall-clock time of one execution.</summary>
    public TimeSpan? WallClock { get; init; }

    /// <summary>Output.</summary>
    public long? OutputBytes { get; init; }

    /// <summary>The destinations a sandbox may reach, <c>host:port</c>; null for the provider's default.</summary>
    public IReadOnlyList<string>? NetworkDestinations { get; init; }
}

/// <summary>How long runs and sessions are kept.</summary>
public sealed record AgentRetention(TimeSpan? Runs = null, TimeSpan? Sessions = null);

/// <summary>A tenant's approval policy.</summary>
public sealed record AgentApprovalPolicy
{
    /// <summary>The rules.</summary>
    public IReadOnlyList<AgentApprovalRule> Rules { get; init; } = [];
}

/// <summary>An approval rule.</summary>
/// <param name="Subject">What it applies to: a tool, a risk, an agent.</param>
public sealed record AgentApprovalRule(string Subject)
{
    /// <summary><c>RequireApproval</c> or <c>Autonomous</c>.</summary>
    public string Mode { get; init; } = "RequireApproval";

    /// <summary>Who may approve.</summary>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>How many must agree.</summary>
    public int? RequiredApprovers { get; init; }

    /// <summary>When it expires.</summary>
    public TimeSpan? ExpiresAfter { get; init; }
}

/// <summary>The Prism-RAG connection of a tenant.</summary>
public sealed record AgentPrismRagSettings
{
    /// <summary>The endpoint.</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>The Prism-RAG tenant.</summary>
    public string? Workspace { get; init; }

    /// <summary>The name of the credential.</summary>
    public string? Credential { get; init; }

    /// <summary>Whether a run may retrieve as the service when no user token is given.</summary>
    public bool AllowServiceIdentity { get; init; }

    /// <summary>The datasets allowed; null for all.</summary>
    public IReadOnlyList<string>? Datasets { get; init; }

    /// <summary>The time limit of a call.</summary>
    public TimeSpan? Timeout { get; init; }
}

/// <summary>A run to start (L06, section 3.2).</summary>
/// <param name="Agent">The agent artefact's name.</param>
/// <param name="Version">Its version, always set.</param>
/// <param name="Run">The run identifier Studio made, so that the run's link is written first.</param>
public sealed record AgentRunStart(string Agent, string Version, RunId Run)
{
    /// <summary>The input.</summary>
    public IReadOnlyList<ChatMessage> Input { get; init; } = [];

    /// <summary>The component's session to continue.</summary>
    public string? Session { get; init; }

    /// <summary>The idempotency key.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The user the run acts for.</summary>
    public string? User { get; init; }

    /// <summary>Limits narrower than the agent's.</summary>
    public LimitSettings? Limits { get; init; }

    /// <summary>A run that nobody follows interactively.</summary>
    public bool Detached { get; init; }

    /// <summary>Tools with an effect replaced by their declared results.</summary>
    public bool DryRun { get; init; }

    /// <summary>Tokens by audience, for retrieval as the user.</summary>
    public IReadOnlyDictionary<string, string> UserTokens { get; init; } = new Dictionary<string, string>();

    /// <summary><c>prism.studio.app</c>, <c>.design</c>, <c>.version</c>, <c>.mode</c>.</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>A started run.</summary>
public sealed record AgentRunStarted(RunId Run, string Session);

/// <summary>A run's state.</summary>
/// <param name="Run">The run.</param>
/// <param name="StatusAt">Since when it has had the status.</param>
/// <param name="LastSequence">The sequence of its last event.</param>
/// <param name="Status"><c>Pending</c>, <c>Running</c>, <c>WaitingForApproval</c>, <c>WaitingForInput</c>, <c>Suspended</c>, <c>Completed</c>, <c>Failed</c> or <c>Cancelled</c>.</param>
public sealed record AgentRunInfo(RunId Run, string Status, DateTimeOffset StatusAt, long LastSequence)
{
    /// <summary>What it waits for.</summary>
    public IReadOnlyList<PendingItem> Pending { get; init; } = [];

    /// <summary>The final answer's text, once the run has ended with one.</summary>
    public string? Output { get; init; }

    /// <summary>The final answer's structured output, for an agent that declares one.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>The cost, once known.</summary>
    public decimal? Cost { get; init; }
}

/// <summary>A run's record as Prism-Agents keeps it, for a run's trace (T11.1; L09, section 3.3).</summary>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent that ran it.</param>
/// <param name="Status">The run's status, as <see cref="AgentRunInfo.Status"/> names it.</param>
public sealed record AgentRunRecord(RunId Run, string Agent, string Status)
{
    /// <summary>The agent's version.</summary>
    public string? AgentVersion { get; init; }

    /// <summary>The run that started this one, for a child run.</summary>
    public RunId? ParentRun { get; init; }

    /// <summary>The tool calls, in the order of their steps and ordinals.</summary>
    public IReadOnlyList<AgentToolCallRecord> ToolCalls { get; init; } = [];

    /// <summary>The passages that reached the model, in order of number; empty until the run has ended.</summary>
    public IReadOnlyList<AgentSourceRecord> Sources { get; init; } = [];

    /// <summary>The error of a run that did not complete.</summary>
    public AgentRunError? Error { get; init; }

    /// <summary>Whether it was a dry run, whose tools with an effect were not executed.</summary>
    public bool DryRun { get; init; }

    /// <summary>The W3C trace context the run was started under, where there was one.</summary>
    public string? TraceParent { get; init; }

    /// <summary>The tokens of its model calls.</summary>
    public long InputTokens { get; init; }

    /// <summary>The tokens of its model calls' answers.</summary>
    public long OutputTokens { get; init; }

    /// <summary>The cost; null when a model had no price.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>When it started.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }
}

/// <summary>A tool call of a run, as the component's journal holds it.</summary>
/// <param name="Step">The step that asked for it.</param>
/// <param name="CallId">The call's identifier.</param>
/// <param name="Tool">The tool's name.</param>
public sealed record AgentToolCallRecord(int Step, string CallId, string Tool)
{
    /// <summary>The arguments the call ran with: content.</summary>
    public JsonElement? Arguments { get; init; }

    /// <summary>The result: content.</summary>
    public JsonElement? Result { get; init; }

    /// <summary><c>Proposed</c>, <c>Started</c>, <c>Completed</c>, <c>Failed</c>, <c>Denied</c>, <c>Rejected</c>, …</summary>
    public string State { get; init; } = "Proposed";

    /// <summary>The attempts started.</summary>
    public int Attempts { get; init; }

    /// <summary>The error code of a failure.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>What screening decided.</summary>
    public string? Verdict { get; init; }

    /// <summary>When its last attempt started.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When it returned.</summary>
    public DateTimeOffset? CompletedAt { get; init; }
}

/// <summary>A passage that reached the model in a run.</summary>
/// <param name="Number">Its number, as the answer's markers name it.</param>
/// <param name="Document">The document's identifier.</param>
public sealed record AgentSourceRecord(int Number, string Document)
{
    /// <summary>The dataset.</summary>
    public string? Dataset { get; init; }

    /// <summary>The document's name.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The pages it comes from.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>Its relevance as the source ranked it.</summary>
    public double Score { get; init; }

    /// <summary>The step that first supplied it.</summary>
    public int Step { get; init; }

    /// <summary>What supplied it: a context provider's key or a tool's name.</summary>
    public string? Origin { get; init; }

    /// <summary>The chunk it is (T10.5), which the source viewer opens the document at.</summary>
    public string? Chunk { get; init; }

    /// <summary>Where on its pages, as the knowledge source gave it.</summary>
    public JsonElement? Positions { get; init; }
}

/// <summary>Why a run did not complete, as the component said.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Message">A message for a person, without content or secrets.</param>
/// <param name="Retryable">Whether a retry of the same request can succeed.</param>
public sealed record AgentRunError(string Code, string Message, bool Retryable)
{
    /// <summary>Further facts, such as the rule or the setting that refused (<c>rule</c>, <c>setting</c>).</summary>
    public IReadOnlyDictionary<string, string> Metadata { get; init; } = new Dictionary<string, string>();
}

/// <summary>A decision of an approval.</summary>
public enum ApprovalVerdict
{
    /// <summary>Approved.</summary>
    Approve,

    /// <summary>Rejected.</summary>
    Reject,

    /// <summary>Approved with changed arguments or input.</summary>
    ApproveWithModification,
}

/// <summary>A person's decision.</summary>
public sealed record ApprovalDecision(ApprovalVerdict Verdict, string DecidedBy)
{
    /// <summary>Why.</summary>
    public string? Reason { get; init; }

    /// <summary>The changed arguments or input.</summary>
    public JsonElement? Modified { get; init; }

    /// <summary>The decider's groups, for assignment by group.</summary>
    public IReadOnlyList<string> DeciderGroups { get; init; } = [];
}

/// <summary>Which approvals to list.</summary>
public sealed record ApprovalQuery
{
    /// <summary>Of one run.</summary>
    public RunId? Run { get; init; }

    /// <summary>Assigned to these.</summary>
    public IReadOnlyList<string>? Assignees { get; init; }

    /// <summary>At most.</summary>
    public int Limit { get; init; } = 100;
}

/// <summary>An audit record to write.</summary>
public sealed record AuditEntry(string ActorKind, string ActorId, string Action, string TargetKind, string TargetId, string Outcome, DateTimeOffset At)
{
    /// <summary>The run.</summary>
    public RunId? Run { get; init; }

    /// <summary>The trace.</summary>
    public string? TraceId { get; init; }

    /// <summary>Details, never content or secrets.</summary>
    public IReadOnlyDictionary<string, string> Details { get; init; } = new Dictionary<string, string>();
}

/// <summary>An audit record as stored.</summary>
public sealed record AuditRecordView(AuditEntry Entry, long Sequence, string Id, string Hash);

/// <summary>A range of the audit chain.</summary>
public record AuditRange
{
    /// <summary>From, inclusive.</summary>
    public long FromSequence { get; init; } = 1;

    /// <summary>To, inclusive.</summary>
    public long? ToSequence { get; init; }

    /// <summary>Of one action.</summary>
    public string? Action { get; init; }

    /// <summary>Of one run.</summary>
    public RunId? Run { get; init; }

    /// <summary>The system chain, not the workspace's: an operator's.</summary>
    public bool System { get; init; }
}

/// <summary>Audit records to read.</summary>
public sealed record AuditQuery : AuditRange
{
    /// <summary>At most.</summary>
    public int Limit { get; init; } = 100;
}

/// <summary>A page of audit records.</summary>
public sealed record AuditPage(IReadOnlyList<AuditRecordView> Records, long? NextSequence);

/// <summary>The outcome of verifying the chain.</summary>
public sealed record AuditVerification(bool Intact, long Checked)
{
    /// <summary>The first record that breaks the chain.</summary>
    public long? FirstBrokenSequence { get; init; }

    /// <summary>Why.</summary>
    public string? Reason { get; init; }
}

/// <summary>A component's long-running operation.</summary>
public sealed record OperationRef(string Component, string Id)
{
    /// <summary><c>Pending</c>, <c>Running</c>, <c>Completed</c>, <c>Failed</c> or <c>Withdrawn</c>.</summary>
    public string State { get; init; } = "Pending";
}

/// <summary>What the sandbox provider gives.</summary>
public sealed record SandboxProbeResult(string Isolation, bool Healthy)
{
    /// <summary>What a person reads.</summary>
    public string? Detail { get; init; }
}

/// <summary>Code to run once.</summary>
public sealed record SandboxRunRequest(string Language, string Code)
{
    /// <summary>Inputs.</summary>
    public IReadOnlyDictionary<string, JsonElement> Inputs { get; init; } = new Dictionary<string, JsonElement>();

    /// <summary>The time limit.</summary>
    public TimeSpan? TimeLimit { get; init; }
}

/// <summary>The outcome of running code.</summary>
public sealed record SandboxRunResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>The result, as JSON.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>How long it took.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Whether it ran out of time.</summary>
    public bool TimedOut { get; init; }

    /// <summary>Whether the output was cut.</summary>
    public bool OutputTruncated { get; init; }
}

/// <summary>The tools an MCP server lists, with the hash of the list as Prism-Agents computes it: the value a pin must equal (T8.3).</summary>
/// <param name="Hash">The hash of the list, <c>sha256:</c> and 64 hexadecimal digits.</param>
/// <param name="Tools">The tools, in the order of their names.</param>
public sealed record McpToolList(string Hash, IReadOnlyList<McpToolInfo> Tools);

/// <summary>A tool an MCP server lists, as the server describes it.</summary>
/// <param name="Name">The server's name for it.</param>
/// <param name="Risk">The risk its own annotations claim, <c>ReadOnly</c> when it claims none: a registration may raise it, never lower it.</param>
public sealed record McpToolInfo(string Name, string Risk)
{
    /// <summary>The server's description, as the model would read it.</summary>
    public string? Description { get; init; }

    /// <summary>The JSON Schema of its arguments.</summary>
    public JsonElement InputSchema { get; init; }
}

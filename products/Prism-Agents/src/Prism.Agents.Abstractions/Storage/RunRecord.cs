using System.Text.Json;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>A run, as the run store keeps it (design 02, section 4.4): its lineage, agent, start, projection of the host's status, progress
/// and outcome. The status follows the run host and is not the authority (STA-12); <see cref="NextStep"/> guards the step commit.</summary>
public sealed record RunRecord
{
    /// <summary>The run's tenant.</summary>
    public required TenantId Tenant { get; init; }

    /// <summary>The run.</summary>
    public required RunId Id { get; init; }

    /// <summary>The root of the run's tree; the run itself for a root run.</summary>
    public required RunId RootRun { get; init; }

    /// <summary>The run that started this one, for a child run.</summary>
    public RunId? ParentRun { get; init; }

    /// <summary>The tool call of the parent that started this run.</summary>
    public string? ParentCallId { get; init; }

    /// <summary>The level of delegation: 0 for a root run.</summary>
    public int Depth { get; init; }

    /// <summary>The run's session.</summary>
    public required SessionId Session { get; init; }

    /// <summary>The end user the run acts for.</summary>
    public UserId? User { get; init; }

    /// <summary>The agent the run started with.</summary>
    public required string AgentName { get; init; }

    /// <summary>The version of the agent in effect.</summary>
    public required string AgentVersion { get; init; }

    /// <summary>The configuration hash of that version.</summary>
    public required string ConfigHash { get; init; }

    /// <summary>The agent that holds the conversation after a handoff; the starting agent when null.</summary>
    public string? ActiveAgent { get; init; }

    /// <summary>The version of <see cref="ActiveAgent"/> the run is pinned to (STA-16): the version the catalogue held for it when the handoff
    /// that gave it the conversation was committed. Null when no handoff set it, and for a run whose record was written before it was kept; the
    /// starting agent always runs at <see cref="AgentVersion"/>.</summary>
    public string? ActiveAgentVersion { get; init; }

    /// <summary>The idempotency key of the start, unique in the tenant.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>The hash of the first request that used the key.</summary>
    public string? RequestHash { get; init; }

    /// <summary>The version of the tenant's settings the run started under.</summary>
    public int? SettingsVersion { get; init; }

    /// <summary>The run's limits.</summary>
    public required RunLimits Limits { get; init; }

    /// <summary>Whether tools with side effects are not executed.</summary>
    public bool DryRun { get; init; }

    /// <summary>The trace the run belongs to, in the W3C form.</summary>
    public string? TraceParent { get; init; }

    /// <summary>How the run host begins the run.</summary>
    public RunStartMode Mode { get; init; }

    /// <summary>The status, as last projected from the run host.</summary>
    public RunStatus Status { get; init; }

    /// <summary>When the status was last projected.</summary>
    public required DateTimeOffset StatusAt { get; init; }

    /// <summary>The host's sequence of the last projection; a projection only moves forward.</summary>
    public long ProjectedSequence { get; init; }

    /// <summary>The run host's reference to the run.</summary>
    public string? HostReference { get; init; }

    /// <summary>The step the next commit must be for.</summary>
    public int NextStep { get; init; }

    /// <summary>The steps committed.</summary>
    public int StepCount { get; init; }

    /// <summary>The input tokens of the committed steps.</summary>
    public long InputTokens { get; init; }

    /// <summary>The output tokens of the committed steps.</summary>
    public long OutputTokens { get; init; }

    /// <summary>The cached input tokens of the committed steps.</summary>
    public long CachedTokens { get; init; }

    /// <summary>The cost of the committed steps whose cost is known; null while none is known.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency { get; init; }

    /// <summary>The running time used so far, which the time limit counts.</summary>
    public TimeSpan ActiveTime { get; init; }

    /// <summary>The final answer's text.</summary>
    public string? Output { get; init; }

    /// <summary>The structured output.</summary>
    public JsonElement? StructuredOutput { get; init; }

    /// <summary>Why the run ended; null while it has not.</summary>
    public RunEndReason? EndReason { get; init; }

    /// <summary>The error of a run that did not complete.</summary>
    public AgentError? Error { get; init; }

    /// <summary>When the run was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When the run host started it.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>The version of the run's tree, on a root run: it moves on by one with each child run created in the tree, so that a child's
    /// reservation from the tree's budget is a conditional write on the root (ORC-4; see <see cref="NewRun.ExpectedTreeVersion"/>). 0 for a
    /// root that has started no child, and for a child run.</summary>
    public long TreeVersion { get; init; }

    /// <summary>Whether the status is terminal: completed, failed or cancelled.</summary>
    public bool IsTerminal => Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled;
}

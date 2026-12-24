using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting;

/// <summary>A run to start on a run host (design 08, section 1). The run exists in the stores already: admission created it.</summary>
/// <param name="Run">The run; the host's idempotency key.</param>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Agent">The agent the run started with, for the host's own events and traces.</param>
/// <param name="AgentVersion">The version of the agent.</param>
/// <param name="InitiatedBy">Who started the run, where known.</param>
/// <param name="Mode">Whether the run begins at once on this instance or when an instance takes it up.</param>
/// <param name="TraceParent">The trace the run belongs to, in the W3C form.</param>
public sealed record RunHostStartRequest(RunId Run, TenantId Tenant, string Agent, string AgentVersion, string? InitiatedBy, RunStartMode Mode, string? TraceParent);

using Prism.Agents.Tenancy;

namespace Prism.Agents.Tools;

/// <summary>What a <see cref="IToolProvider"/> is told when it creates the tools of a run (design 06, section 1): the tenant, the run, the agent,
/// the end user and the host's services. Prism-RAG's <c>ToolActivationContext</c>, with its workspace replaced by the tenant.</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent the tools are created for.</param>
/// <param name="User">The end user the run acts for; null for an anonymous run.</param>
/// <param name="Services">The host's services.</param>
public sealed record ToolActivationContext(TenantId Tenant, RunId Run, string Agent, RunPrincipal? User, IServiceProvider Services);

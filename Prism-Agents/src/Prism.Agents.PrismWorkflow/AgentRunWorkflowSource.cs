using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using WorkflowTenancy = Prism.Workflows.Abstractions.Tenancy;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Answers Prism AI Workflow's lookups of run graphs from the agent catalogue (design 08, section 3.9; STA-16): a version the catalogue
/// holds yields its graph, bound for the tenant when the agent belongs to one; a name with no version yields the current version. A version this
/// process does not hold, and that a process reported within <see cref="PrismWorkflowRunHostOptions.VersionGrace"/>, is not refused: the lookup
/// throws, Prism AI Workflow reschedules the claim, and a process that holds the version takes the run (STO-7). Past the grace, the answer is
/// null, and Prism AI Workflow ends the instance with <c>WorkflowVersionUnavailable</c>: a run is never resumed under another version.</summary>
internal sealed class AgentRunWorkflowSource(IAgentCatalog catalog, IAgentVersionStore versions, IOptions<PrismWorkflowRunHostOptions> options, TimeProvider time,
    ILogger<AgentRunWorkflowSource>? logger = null) : IWorkflowDefinitionSource
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public async ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (AgentRunWorkflow.AgentOf(lookup.Name) is not { } name)
        {
            return null;
        }

        var tenant = WorkflowTenancy.Normalize(lookup.TenantId) is { Length: > 0 } t ? new TenantId(t) : TenantId.Default;
        var agent = await catalog.FindAsync(name, lookup.Version, tenant, cancellationToken);
        if (agent is not null)
        {
            var registered = catalog.Registered.Any(a => string.Equals(a.Name, agent.Name, StringComparison.Ordinal) && string.Equals(a.Version, agent.Version, StringComparison.Ordinal));
            return new ResolvedWorkflow(new AgentRunWorkflow(agent.Name, agent.Version, agent.Definition.Tools.Select(t => t.Name)))
            {
                // An agent that a source supplied for this tenant is this tenant's; one registered with the host is everyone's.
                TenantId = registered ? null : WorkflowTenancy.Normalize(lookup.TenantId),
            };
        }

        if (lookup.Version is not { } version)
        {
            return null;
        }

        // A version this process does not hold: within the grace another process holds it, and the claim is rescheduled for it to take.
        if (await versions.GetAsync(name, version, cancellationToken) is { } seen && time.GetUtcNow() - seen.LastSeenAt <= options.Value.VersionGrace)
        {
            _logger.LogInformation("The version {Version} of the agent {Agent} is not held by this process; it was reported at {LastSeen}, within the grace of {Grace}, and its run waits for a process that holds it.",
                version, name, seen.LastSeenAt, options.Value.VersionGrace);
            throw new AgentVersionElsewhereException(name, version);
        }

        return null;
    }
}

/// <summary>The version of an agent that a lookup asked for is held by another process of the host, not this one (design 08, section 3.9).</summary>
internal sealed class AgentVersionElsewhereException(string agent, string version)
    : Exception($"The version '{version}' of the agent '{agent}' is not held by this process; another process reported it within the grace period.");

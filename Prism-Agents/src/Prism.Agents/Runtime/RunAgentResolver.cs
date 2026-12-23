using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Finds the version of the agent a run started with, every time the run is entered (design 04, section 2.2; STA-16). A run is never
/// migrated to another version: when the catalogue no longer holds the version, or holds it with another configuration, the run must end with
/// <see cref="RunEndReason.AgentVersionUnavailable"/>. The stepper (WP-1.5) ends it.</summary>
internal sealed class RunAgentResolver(IAgentCatalog catalog)
{
    public async ValueTask<RunAgentResolution> ResolveAsync(RunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        AgentDescriptor? agent;
        try
        {
            agent = await catalog.FindAsync(run.AgentName, run.AgentVersion, run.Tenant, ct);
        }
        catch (AgentConfigurationException)
        {
            agent = null;
        }

        return agent is not null && string.Equals(agent.ConfigHash, run.ConfigHash, StringComparison.Ordinal)
            ? new RunAgentResolution(agent, null)
            : new RunAgentResolution(null, AgentErrorCatalogue.Create(AgentErrorCodes.AgentVersionUnavailable,
                agent is null
                    ? $"The version '{run.AgentVersion}' of the agent '{run.AgentName}' that the run started with is no longer available."
                    : $"The version '{run.AgentVersion}' of the agent '{run.AgentName}' is now registered with another configuration; the run is not migrated to it."));
    }
}

/// <summary>The agent of a run, or why the run must end.</summary>
/// <param name="Agent">The version the run started with.</param>
/// <param name="Error">Why it is not available; the run ends with <see cref="RunEndReason.AgentVersionUnavailable"/>.</param>
internal sealed record RunAgentResolution(AgentDescriptor? Agent, AgentError? Error)
{
    public RunEndReason? EndReason => Error is null ? null : RunEndReason.AgentVersionUnavailable;
}

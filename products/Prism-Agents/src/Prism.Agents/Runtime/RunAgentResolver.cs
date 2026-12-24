using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Finds the version of the agent a run started with, every time the run is entered (design 04, section 2.2; STA-16). A run is never
/// migrated to another version: when the catalogue no longer holds the version, or holds it with another configuration, the run must end with
/// <see cref="RunEndReason.AgentVersionUnavailable"/>. The stepper (WP-1.5) ends it. After a handoff the run's agent is the one that holds the
/// conversation, at the version the handoff's commit pinned on the run's record (<see cref="RunRecord.ActiveAgentVersion"/>), never migrated
/// either; a record written before the version was kept has none, and its agent runs at the version the catalogue holds for it now.</summary>
internal sealed class RunAgentResolver(IAgentCatalog catalog)
{
    public async ValueTask<RunAgentResolution> ResolveAsync(RunRecord run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.ActiveAgent is { } active && !string.Equals(active, run.AgentName, StringComparison.Ordinal))
        {
            return await ResolveActiveAsync(run, active, ct);
        }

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

    // The agent that holds the conversation after a handoff (design 04, section 10.3; WP-7.3; STA-16): the version its handoff pinned, or its
    // current version for a record that pinned none.
    private async ValueTask<RunAgentResolution> ResolveActiveAsync(RunRecord run, string active, CancellationToken ct)
    {
        var version = run.ActiveAgentVersion;
        AgentDescriptor? agent;
        try
        {
            agent = await catalog.FindAsync(active, version, run.Tenant, ct);
        }
        catch (AgentConfigurationException)
        {
            agent = null;
        }

        return agent is not null
            ? new RunAgentResolution(agent, null)
            : new RunAgentResolution(null, AgentErrorCatalogue.Create(AgentErrorCodes.AgentVersionUnavailable, version is null
                ? $"The agent '{active}' that holds the run's conversation after a handoff is no longer registered."
                : $"The version '{version}' of the agent '{active}' that holds the run's conversation after a handoff is no longer available."));
    }
}

/// <summary>The agent of a run, or why the run must end.</summary>
/// <param name="Agent">The version the run started with.</param>
/// <param name="Error">Why it is not available; the run ends with <see cref="RunEndReason.AgentVersionUnavailable"/>.</param>
internal sealed record RunAgentResolution(AgentDescriptor? Agent, AgentError? Error)
{
    public RunEndReason? EndReason => Error is null ? null : RunEndReason.AgentVersionUnavailable;
}

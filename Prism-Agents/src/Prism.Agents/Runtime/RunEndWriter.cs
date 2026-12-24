using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>The engine's seam for an end that a run host decides (design 08, section 1; WP-4.1): <see cref="RunEnder"/>, with the after-run hooks
/// of the run's agent observing the end as the stepper's ender does, and the run's last event emitted through the segment that holds the run,
/// where the host gives one.</summary>
internal sealed class RunEndWriter(IServiceProvider services, IRunStore runs, IStepJournal journal, IAgentCatalog catalog, TimeProvider time) : IRunEndWriter
{
    public async ValueTask<RunCompletion> EndAsync(TenantId tenant, RunId run, RunCompletion completion, IRunSegment? segment, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(completion);
        var record = await runs.GetAsync(tenant, run, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{tenant}' has no run '{run}'."));
        if (record.IsTerminal)
        {
            return RunEnder.Completion(record);
        }

        var ender = new RunEnder(runs, journal, time);
        var resolution = await new RunAgentResolver(catalog).ResolveAsync(record, ct);
        if (resolution.Agent is { } agent && Hooks.HookPipeline.For(agent.Definition, services) is { HasRunHooks: true } hooks)
        {
            ender.Observe = (r, c, token) => RunHooks.ObserveAsync(hooks, r, agent.Definition, c, services, journal, token);
        }

        var events = segment is null ? null : await RunEventWriter.ForAsync(segment, record, runs, time, ct);
        return (await ender.EndAsync(tenant, run, completion, events, ct)).Completion;
    }
}

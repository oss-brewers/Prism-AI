using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Starts runs (design 04, section 4). It is for the host application's own code, which has already decided that its caller may
/// start the run: it checks no permission. What a caller reaches from outside goes through the run controls, which check one.</summary>
public interface IAgentRunner
{
    /// <summary>Admits a run, creates it and starts it on the run host: resolves the tenant, reads its status and settings, resolves the
    /// agent's version, checks the tenant's policy, the input and the limits, creates the run with its session and input under the quota on
    /// concurrent runs, and hands it to the host. A start with an idempotency key that was seen returns the first run.</summary>
    /// <param name="request">The request.</param>
    /// <param name="ct">Cancels the start; not the run.</param>
    /// <returns>The run.</returns>
    /// <exception cref="RunRefusedException">The run was refused, with a code of the catalogue; nothing was created, or, for
    /// <c>host.start_refused</c>, the run was created and ended.</exception>
    ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct);

    /// <summary>Starts a run and waits for it to end.</summary>
    /// <param name="request">The request.</param>
    /// <param name="ct">Stops the waiting; not the run.</param>
    /// <returns>The run's result.</returns>
    /// <exception cref="RunRefusedException">The run was refused.</exception>
    ValueTask<RunResult> RunAsync(RunRequest request, CancellationToken ct);

    /// <summary>Starts a run and returns its events as they come, text deltas included, from its first event to its last.</summary>
    /// <param name="request">The request.</param>
    /// <param name="ct">Ends the reading; not the run.</param>
    /// <returns>The events.</returns>
    /// <exception cref="RunRefusedException">The run was refused; thrown at the first enumeration.</exception>
    IAsyncEnumerable<RunEvent> RunStreamingAsync(RunRequest request, CancellationToken ct);

    /// <summary>A handle to a run that exists.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The handle.</returns>
    /// <exception cref="AgentException"><c>run.not_found</c>: the tenant has no such run.</exception>
    ValueTask<RunHandle> AttachAsync(TenantId tenant, RunId run, CancellationToken ct);
}

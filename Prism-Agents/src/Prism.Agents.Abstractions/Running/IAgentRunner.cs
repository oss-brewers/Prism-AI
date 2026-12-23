namespace Prism.Agents;

/// <summary>Starts runs (design 04, section 4). It is for the host application's own code, which has already decided that its caller may
/// start the run: it checks no permission. What a caller reaches from outside goes through the run controls, which check one.</summary>
/// <remarks><c>RunAsync</c> and <c>AttachAsync</c> join with the run host and the result (WP-1.8 and WP-1.9; STATUS.md, section 4).</remarks>
public interface IAgentRunner
{
    /// <summary>Admits a run and creates it: resolves the tenant, reads its status and settings, resolves the agent's version, checks the
    /// tenant's policy, the input and the limits, and creates the run with its session and input under the quota on concurrent runs. A start
    /// with an idempotency key that was seen returns the first run.</summary>
    /// <param name="request">The request.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <returns>The run.</returns>
    /// <exception cref="RunRefusedException">The run was refused, with a code of the catalogue; nothing was created.</exception>
    ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct);
}

namespace PrismRag.Infrastructure.Hosting;

/// <summary>How much work of one kind is in flight across the deployment, in one state.</summary>
/// <param name="Kind">The kind of work, such as <c>runs.agent</c>.</param>
/// <param name="State">Its state, such as <c>running</c>, <c>queued</c> or <c>suspended</c>.</param>
/// <param name="Count">How many.</param>
public sealed record ActiveWorkCount(string Kind, string State, long Count);

/// <summary>
/// Counts work in flight across every workspace for the system status (FR-ADM-002): a module that keeps long-running
/// work registers one, and the Platform module's status page shows what each counts, without knowing the module.
/// </summary>
public interface IActiveWorkCounter
{
    /// <summary>The work in flight now, by kind and state; kinds and states with none may be left out.</summary>
    Task<IReadOnlyList<ActiveWorkCount>> CountAsync(CancellationToken cancellationToken);
}

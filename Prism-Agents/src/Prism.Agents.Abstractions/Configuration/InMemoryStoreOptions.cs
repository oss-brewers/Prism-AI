namespace Prism.Agents;

/// <summary>The settings of the in-memory stores, under <c>Prism:Agents:Stores:InMemory</c> (design 02, section 11; STO-2, DX-1). They are
/// for development, tests and the embedded shape; nothing they hold survives the process.</summary>
public sealed class InMemoryStoreOptions
{
    /// <summary>Whether the in-memory stores may be used in the production environment. Default: false, so that a production host with no
    /// durable store fails at start-up instead of losing its runs.</summary>
    public bool AllowInProduction { get; set; }

    /// <summary>The most runs kept for one tenant; past it, the oldest finished runs are evicted first. Default: 10,000.</summary>
    public int MaxRunsPerTenant { get; set; } = 10_000;

    /// <summary>The most sessions kept for one tenant; past it, the least recently updated sessions with no run in flight are evicted first.
    /// Default: 10,000.</summary>
    public int MaxSessionsPerTenant { get; set; } = 10_000;
}

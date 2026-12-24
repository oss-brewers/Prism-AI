namespace Prism.Agents;

/// <summary>The deployment's retention of content (design 02, section 10; NFR-SEC-2): <c>Prism:Agents:Retention</c>. A tenant's settings may set
/// its own periods within <see cref="Minimum"/> and <see cref="Maximum"/>. Sessions keep the period of <c>Prism:Agents:Sessions:Retention</c>.
/// Audit records have a retention of their own, which <c>prism-agents audit purge</c> applies.</summary>
public sealed class RetentionOptions
{
    /// <summary>How long a finished run is kept, with its journal, context items and files, after it ended; kept until deleted when null.
    /// Default: 90 days.</summary>
    public TimeSpan? Runs { get; set; } = TimeSpan.FromDays(90);

    /// <summary>How long a file whose writing never finished is kept. Default: 24 hours.</summary>
    public TimeSpan UnfinishedFiles { get; set; } = TimeSpan.FromHours(24);

    /// <summary>The shortest period a tenant may set. Default: 1 day.</summary>
    public TimeSpan Minimum { get; set; } = TimeSpan.FromDays(1);

    /// <summary>The longest period a tenant may set; no bound when null. Default: none.</summary>
    public TimeSpan? Maximum { get; set; }

    /// <summary>How often a host process runs the retention service and the tenant deletions that are due; not in this process when null, where
    /// the operator runs <c>prism-agents retention purge</c> instead. One process at a time runs it. Default: none.</summary>
    public TimeSpan? Interval { get; set; }

    /// <summary>How many runs, sessions or files one batch deletes. Default: 200.</summary>
    public int BatchSize { get; set; } = 200;
}

using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:workflowhost.prismworkflow</c> and
/// <c>Prism:Rag:Plugins:WorkflowHost:Options</c>.
/// </summary>
public sealed class PrismWorkflowHostOptions
{
    /// <summary>
    /// The database of Prism Workflow's stores: the platform's own, whose migrator created the schema <c>prism_workflow</c>. Empty, the
    /// default, for the platform's connection string.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>The role the stores' sessions take, so that the row-level policies apply; empty for the platform's.</summary>
    public string? ApplicationRole { get; set; }

    /// <summary>The replica's name, as its leases carry it; the machine and process when empty.</summary>
    public string? Replica { get; set; }

    /// <summary>How long a lease lasts; it is renewed at a third of that. A replica that died is taken over after it.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How many runs one replica executes at once.</summary>
    [Range(1, 10_000)]
    public int MaximumConcurrentRuns { get; set; } = 100;

    /// <summary>How many instances one claim of the dispatcher takes at most.</summary>
    [Range(1, 1000)]
    public int ClaimBatchSize { get; set; } = 10;

    /// <summary>How often Prism Workflow's sweeper applies the expiry of approvals set by policy.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan ApprovalSweepInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often an observer reads a run's events that another replica stores; this replica's wake it at once.</summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:01:00")]
    public TimeSpan ObserveInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Whether Prism Workflow's own instance interface is mapped under <c>/internal/prism-workflow</c> (FR-EXT-010): read only, for
    /// platform administrators, so that a run is found by its run id (the instance's correlation id) beside the
    /// instances of Prism Workflow's other hosts. Off by default.
    /// </summary>
    public bool InstanceInterface { get; set; }
}

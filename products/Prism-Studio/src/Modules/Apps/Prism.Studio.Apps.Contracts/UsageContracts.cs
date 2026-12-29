namespace Prism.Studio.Apps;

/// <summary>What usage shows of a run the gateway's ledger names by its tag (T11.3; design 09, section 2.3): its app, its design and the version
/// it ran, and whether it was a test. Read from the run's link; the ledger itself is never copied.</summary>
/// <param name="Run">The run, as the ledger's run tag holds it.</param>
public sealed record UsageRunFacts(string Run)
{
    /// <summary>The app, for a run of an app.</summary>
    public Guid? App { get; init; }

    /// <summary>The app's slug.</summary>
    public string? AppSlug { get; init; }

    /// <summary>The app's name.</summary>
    public string? AppName { get; init; }

    /// <summary>The design.</summary>
    public Guid Design { get; init; }

    /// <summary>The design's slug.</summary>
    public string? DesignSlug { get; init; }

    /// <summary>The design's name.</summary>
    public string? DesignName { get; init; }

    /// <summary>The version of the design the run ran; null for a run of a draft.</summary>
    public int? Version { get; init; }

    /// <summary>Live, test or evaluation.</summary>
    public RunMode Mode { get; init; }
}

/// <summary>The links of the runs the gateway's ledger names (T11.3), read a page of runs at a time.</summary>
public interface IUsageRuns
{
    /// <summary>The most runs one call reads.</summary>
    const int PageSize = 1000;

    /// <summary>The facts of the runs among those given that the workspace has links for; at most <see cref="PageSize"/> runs a call. A run
    /// without a link is left out.</summary>
    ValueTask<IReadOnlyDictionary<string, UsageRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<string> runs, CancellationToken ct);
}

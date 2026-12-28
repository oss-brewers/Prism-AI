namespace Prism.Studio.Apps;

/// <summary>What the inbox shows of the run an item waits in (T11.2; L09, section 3.4): its app and design, how it runs and who started it, and the
/// component's own reference of it.</summary>
/// <param name="Run">The run.</param>
/// <param name="Component">The component that runs it.</param>
/// <param name="ComponentRef">The component's reference: a flow's instance, a run of Prism-Agents.</param>
public sealed record InboxRunFacts(RunId Run, RunComponent Component, string ComponentRef)
{
    /// <summary>The app's slug, for a run of an app.</summary>
    public string? App { get; init; }

    /// <summary>The design's slug.</summary>
    public string? Design { get; init; }

    /// <summary>Live, test or evaluation.</summary>
    public RunMode Mode { get; init; }

    /// <summary>Who started it, as its subject.</summary>
    public string? StartedBy { get; init; }
}

/// <summary>The runs the inbox's items wait in, read from the Apps module's links (T11.2).</summary>
public interface IInboxRuns
{
    /// <summary>The facts of the runs among those given that the workspace has links for.</summary>
    ValueTask<IReadOnlyDictionary<RunId, InboxRunFacts>> FindAsync(WorkspaceId workspace, IReadOnlyCollection<RunId> runs, CancellationToken ct);
}

/// <summary>An item that has begun to wait for a person, as a run's follower sees it (T11.2).</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Id">The inbox identifier.</param>
/// <param name="Kind"><c>toolApproval</c>, <c>stepApproval</c> or <c>question</c>.</param>
/// <param name="Run">The run that waits.</param>
public sealed record InboxArrival(WorkspaceId Workspace, string Id, string Kind, RunId Run)
{
    /// <summary>Who may decide it, as the component named them; none for everyone who may decide approvals.</summary>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>A short title of what is asked, without its content: a tool's name, a node's.</summary>
    public string? Title { get; init; }
}

/// <summary>What the followers tell the inbox (T11.2): an item arrived, an item was decided or answered, a run ended with whatever it still
/// waited for. The inbox's streams and notifications are fed from these, not by polling the components.</summary>
public interface IInboxSignals
{
    /// <summary>An item began to wait.</summary>
    ValueTask AddedAsync(InboxArrival item, CancellationToken ct);

    /// <summary>An item no longer waits: decided, answered or expired; with no identifier, every item of the run.</summary>
    ValueTask RemovedAsync(WorkspaceId workspace, RunId run, string? id, CancellationToken ct);
}

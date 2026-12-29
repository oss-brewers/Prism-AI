namespace Prism.Studio.Apps;

/// <summary>A message of a platform's conversation, as the Channels module hands it to the app of its channel (T9.6; L07, section 10).</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="App">The app of kind <c>channel</c>.</param>
/// <param name="Conversation">Who the session belongs to: the channel's conversation at the platform, so that a group's members share one.</param>
/// <param name="Text">What the person wrote.</param>
/// <param name="IdempotencyKey">The key of the platform's message, so that a platform's retry starts one run.</param>
public sealed record ChannelTurn(WorkspaceId Workspace, Guid App, string Conversation, string Text, string IdempotencyKey)
{
    /// <summary>The conversation's session, after its first turn.</summary>
    public Guid? Session { get; init; }

    /// <summary>The member the sender is, where the workspace linked the platform's directory to its members: the run carries them and their access
    /// to documents. Null for a visitor of the app, whose run carries the app's own principal.</summary>
    public Principal? Member { get; init; }
}

/// <summary>What a channel's turn started: a run, or the answer to the one question the session's run was waiting on.</summary>
/// <param name="Run">The run that answers the message.</param>
/// <param name="Session">The conversation's session.</param>
/// <param name="Component">The component that runs it, which names its inbox items.</param>
public sealed record ChannelTurnStarted(RunId Run, Guid Session, RunComponent Component)
{
    /// <summary>Whether the message answered a question of a run that was already followed.</summary>
    public bool Answered { get; init; }
}

/// <summary>The app runner as the Channels module uses it (L01, section 9): a detached run of a channel app with the trigger <c>channel</c>, or the
/// answer to its waiting question, and the run's events for the job that follows it.</summary>
public interface IChannelRuns
{
    /// <summary>Whether the workspace has an app of kind <c>channel</c> of that identifier.</summary>
    ValueTask<bool> IsChannelAppAsync(WorkspaceId workspace, Guid app, CancellationToken ct);

    /// <summary>Starts a detached run of the app in the conversation's session (a new one when it has none), or answers the question its run waits
    /// on. Refused with <c>studio.session.busy</c> while another run holds the session, and <c>studio.session.waiting</c> while its run waits on
    /// anything but one question.</summary>
    Task<Result<ChannelTurnStarted>> TurnAsync(ChannelTurn turn, CancellationToken ct);

    /// <summary>The run's events in Studio's vocabulary, read as the app, from after the event given.</summary>
    IAsyncEnumerable<StudioEvent> FollowAsync(WorkspaceId workspace, Guid app, RunId run, string? lastEventId, CancellationToken ct);
}

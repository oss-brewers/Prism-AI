using System.Text.Json;

namespace Prism.Studio.Apps.Domain;

/// <summary>Who a session is with: a signed-in user, or a visitor of a public app.</summary>
public abstract record SessionParty
{
    /// <summary>A user of the workspace.</summary>
    public sealed record User(Guid Id) : SessionParty;

    /// <summary>A visitor, by the identifier the app gave them.</summary>
    public sealed record Visitor(string Id) : SessionParty;
}

/// <summary>A conversation of an app (L02, section 6): one at a time, through <see cref="BusyRun"/>, which the store sets by compare-and-set.</summary>
/// <param name="Id">The session.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="App">Its app.</param>
/// <param name="Party">Who it is with.</param>
public sealed record Session(Guid Id, WorkspaceId Workspace, Guid App, SessionParty Party)
{
    /// <summary>Its title.</summary>
    public string? Title { get; init; }

    /// <summary>The session identifier given to Prism-Agents, made on the first turn.</summary>
    public string? ComponentSession { get; init; }

    /// <summary>Conversation variables that persist between turns.</summary>
    public JsonElement Variables { get; init; } = Plans.PlanJson.EmptyObject;

    /// <summary>The run in progress; null when the session is free.</summary>
    public string? BusyRun { get; init; }

    /// <summary>How many messages it has.</summary>
    public int MessageCount { get; init; }

    /// <summary>When it was made.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it was last used.</summary>
    public DateTimeOffset LastActivityAt { get; init; }

    /// <summary>Whether its user pinned it, which lists it first (T9.1).</summary>
    public bool Pinned { get; init; }

    /// <summary>Whether its title is its user's, which no title made after the first turn replaces (T9.1).</summary>
    public bool TitleByUser { get; init; }
}

/// <summary>A file a message carries: an attachment of the chat app (T9.1), or a file the run made.</summary>
/// <param name="Id">The attachment, or the file's identifier in the run.</param>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its size.</param>
public sealed record MessageAttachment(string Id, string Name, string MediaType, long SizeBytes);

/// <summary>A message of a session's transcript.</summary>
/// <param name="Id">The message.</param>
/// <param name="Session">Its session.</param>
/// <param name="Role"><c>user</c>, <c>assistant</c>, <c>system</c> or <c>notice</c>.</param>
/// <param name="Text">Its text.</param>
public sealed record Message(Guid Id, Guid Session, string Role, string Text)
{
    /// <summary>Its place in the transcript, from 1.</summary>
    public int Ordinal { get; init; }

    /// <summary>The run it belongs to.</summary>
    public RunId? Run { get; init; }

    /// <summary>When it was written.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>The files it carries (T9.1): the user's attachments, or the files an answer gave.</summary>
    public IReadOnlyList<MessageAttachment> Attachments { get; init; } = [];

    /// <summary>An answer's citations as the run's <c>message.completed</c> gave them; null without any.</summary>
    public System.Text.Json.JsonElement? Citations { get; init; }

    /// <summary>An answer's usage; null when not known.</summary>
    public System.Text.Json.JsonElement? Usage { get; init; }

    /// <summary>The user's rating of an answer: 1 or -1; null without one.</summary>
    public int? Feedback { get; init; }

    /// <summary>The comment with the rating.</summary>
    public string? FeedbackComment { get; init; }

    /// <summary>The follow-up questions suggested after an answer, where the app asks for them.</summary>
    public IReadOnlyList<string> Suggestions { get; init; } = [];
}

/// <summary>The link of a run (L02, section 6): Studio's record of a run the components hold, written before the run starts.</summary>
/// <param name="Run">The run.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Component">The component that runs it.</param>
/// <param name="ComponentRef">The component's identifier: the agent run, or the workflow instance.</param>
public sealed record RunLink(RunId Run, WorkspaceId Workspace, RunComponent Component, string ComponentRef)
{
    /// <summary>The app, for a run of an app.</summary>
    public Guid? App { get; init; }

    /// <summary>The design.</summary>
    public required Guid Design { get; init; }

    /// <summary>The design's version; null for a test of a draft.</summary>
    public Guid? DesignVersion { get; init; }

    /// <summary>The number of the app's live version the run started on, read once when it started (T9.3); null for a test of a draft and for a
    /// link written before the number was recorded.</summary>
    public int? Version { get; init; }

    /// <summary>The artefact run.</summary>
    public required Artefacts.ArtefactRef Artefact { get; init; }

    /// <summary>The session.</summary>
    public Guid? Session { get; init; }

    /// <summary>Live, test or evaluation.</summary>
    public RunMode Mode { get; init; }

    /// <summary>What started it.</summary>
    public RunTrigger Trigger { get; init; }

    /// <summary>The kind of who started it: <c>user</c>, <c>app</c>, <c>system</c>.</summary>
    public required string StartedByKind { get; init; }

    /// <summary>Who started it.</summary>
    public required string StartedBy { get; init; }

    /// <summary>When it started.</summary>
    public DateTimeOffset StartedAt { get; init; }

    /// <summary>How it ended; null while it runs.</summary>
    public string? FinalStatus { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Its cost, when known.</summary>
    public decimal? Cost { get; init; }
}

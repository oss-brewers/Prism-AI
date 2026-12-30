using System.Text.Json;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Chat;

/// <summary>The chat app's own error codes (T9.1).</summary>
public static class ChatErrors
{
    /// <summary>A file larger than the app allows (413).</summary>
    public const string AttachmentTooLarge = "studio.attachment.too_large";

    /// <summary>A file of a type the app does not take, or a chat that takes no files (422).</summary>
    public const string AttachmentRefused = "studio.attachment.refused";

    /// <summary>A request the chat cannot read (400).</summary>
    public const string Invalid = "studio.validation";

    /// <summary>A refusal of a field of the request.</summary>
    public static Error Field(string field, string message) =>
        new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>A person's turn in a chat (L09, section 3.1).</summary>
/// <param name="Text">What they wrote.</param>
public sealed record ChatTurnRequest(string Text)
{
    /// <summary>The attachments it names.</summary>
    public IReadOnlyList<Guid> Attachments { get; init; } = [];

    /// <summary>The fields asked before the first turn, or a form's answer.</summary>
    public JsonElement Fields { get; init; } = Plans.PlanJson.EmptyObject;

    /// <summary>The caller's key for a repeated request.</summary>
    public string? IdempotencyKey { get; init; }
}

/// <summary>What a turn started: a run, or the answer to the question its session's run waits on.</summary>
/// <param name="Run">The run that answers the turn.</param>
/// <param name="Session">The session.</param>
/// <param name="App">The app.</param>
/// <param name="Principal">Who the run's events are read as.</param>
public sealed record ChatTurnStarted(RunId Run, Guid Session, App App, Principal Principal)
{
    /// <summary>The question the turn answered, when its session's run was waiting on one; null for a new run.</summary>
    public string? Answered { get; init; }
}

/// <summary>A session as its list shows it: the session and whether a run holds it.</summary>
/// <param name="Session">The session.</param>
/// <param name="State"><c>idle</c>, <c>running</c> or <c>waiting</c>.</param>
public sealed record ChatSessionState(Session Session, string State);

/// <summary>
/// The chat app's back end (T9.1; L07, sections 2, 3 and 8): a conversation is a session of an app whose every turn is a governed run started by
/// the app runner, and what stays of the moved Conversations module is what is about the conversation: sessions listed, renamed, pinned and
/// deleted; the transcript's paging; feedback on an answer; attachments with the app's type and size limits; and a message to a session whose
/// run waits on one question, which answers it.
/// </summary>
public sealed class ChatService(IAppStore apps, ISessionStore sessions, IConversationStore conversations, IAttachmentStore attachments, IAppRunner runner,
    RunComponents components, IAgentPlane agents, TimeProvider time, IPermissionService? permissions = null, Infrastructure.Limits.IRateLimiter? limiter = null)
{
    /// <summary>The longest message.</summary>
    public const int MaximumTextLength = 100_000;

    /// <summary>The longest comment of a rating.</summary>
    public const int MaximumCommentLength = 2_000;

    private static readonly string[] WaitingStatuses = ["WaitingForInput", "WaitingForApproval", "Waiting", "Suspended"];

    /// <summary>The chat app a caller may use, with who they act as and whose sessions are theirs (L07, section 8).</summary>
    public async Task<Result<(App App, Principal Principal, SessionParty Party)>> OpenAsync(Caller caller, string app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var workspace = caller.Principal.Workspace;
        var found = Guid.TryParse(app, out var id) ? await apps.GetAsync(workspace, id, ct) : await apps.FindBySlugAsync(workspace, app ?? string.Empty, ct);
        if (found is null || found.Kind != AppKind.Chat)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such chat app.");
        }

        var principal = await AppRunner.AuthoriseAsync(caller, found, permissions, ct);
        return principal.IsFailure ? principal.Error! : (found, principal.Value, AppRunner.PartyOf(caller, principal.Value));
    }

    /// <summary>A session of the app that is the caller's; refused as not found otherwise, so that another person's session is not known to exist.</summary>
    public async Task<Result<(App App, Principal Principal, Session Session)>> SessionAsync(Caller caller, string app, Guid session, CancellationToken ct)
    {
        var opened = await OpenAsync(caller, app, ct);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var (found, principal, party) = opened.Value;
        var current = await sessions.GetAsync(found.Workspace, session, ct);
        return current is null || current.App != found.Id || current.Party != party
            ? StudioErrors.Create(StudioErrors.NotFound, "There is no such session.")
            : (found, principal, current);
    }

    /// <summary>The caller's sessions of the app, pinned first and then the most recent, each with whether a run holds it.</summary>
    public async Task<Result<Page<ChatSessionState>>> ListAsync(Caller caller, string app, string? cursor, int limit, CancellationToken ct)
    {
        var opened = await OpenAsync(caller, app, ct);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var (found, _, party) = opened.Value;
        var page = await conversations.ListAsync(found.Workspace, found.Id, party, cursor, limit, ct);
        var reader = AppRunner.AppPrincipal(found);
        var items = new List<ChatSessionState>(page.Items.Count);
        foreach (var session in page.Items)
        {
            items.Add(new ChatSessionState(session, session.BusyRun is { } busy ? await StateAsync(reader, new RunId(busy), ct) : "idle"));
        }

        return new Page<ChatSessionState>(items, page.NextCursor);
    }

    private async Task<string> StateAsync(Principal reader, RunId run, CancellationToken ct)
    {
        try
        {
            return await components.GetRunAsync(reader, run, ct) is { } info && WaitingStatuses.Contains(info.Status) ? "waiting" : "running";
        }
        catch (PlaneException)
        {
            return "running";
        }
    }

    /// <summary>A turn (L07, sections 1 and 2): a new run of the app in the session, or in a new one; or, when the session's run waits on exactly one
    /// question, the answer to it. A session whose run waits on anything else is <c>studio.session.waiting</c>; one whose run is running is
    /// <c>studio.session.busy</c>.</summary>
    public async Task<Result<ChatTurnStarted>> TurnAsync(Caller caller, string app, Guid? session, ChatTurnRequest turn, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(turn);
        if (string.IsNullOrWhiteSpace(turn.Text) || turn.Text.Length > MaximumTextLength)
        {
            return ChatErrors.Field("text", $"A message has 1 to {MaximumTextLength} characters.");
        }

        if (turn.Fields.ValueKind is not JsonValueKind.Object)
        {
            return ChatErrors.Field("fields", "fields is an object.");
        }

        var opened = await OpenAsync(caller, app, ct);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var (found, principal, party) = opened.Value;
        var settings = ChatSettings.Of(found);
        if (turn.Attachments.Count > 0 && !settings.Attachments.Enabled)
        {
            return new Error(ChatErrors.AttachmentRefused, "This chat takes no attachments.", ErrorKind.Unprocessable);
        }

        if (turn.Attachments.Count > settings.Attachments.MaxFiles)
        {
            return ChatErrors.Field("attachments", $"A message names at most {settings.Attachments.MaxFiles} attachments.");
        }

        if (session is { } existing)
        {
            var current = await sessions.GetAsync(found.Workspace, existing, ct);
            if (current is null || current.App != found.Id || current.Party != party)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such session.");
            }

            if (current.BusyRun is { } busy)
            {
                return await AnswerAsync(found, caller, principal, current, new RunId(busy), turn, ct);
            }
        }
        else if (settings.Missing(turn.Fields) is { Count: > 0 } missing)
        {
            return new Error(ChatErrors.Invalid, "The chat asks for fields before its first message.", ErrorKind.Validation)
            {
                Fields = [.. missing.Select(name => new FieldError($"fields.{name}", "required", $"{name} is required."))],
            };
        }

        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(found.Id), caller, new AppInput(turn.Text.Trim())
        {
            Fields = turn.Fields.Clone(),
            Attachments = turn.Attachments,
        })
        {
            Session = session,
            Trigger = RunTrigger.Chat,
            IdempotencyKey = turn.IdempotencyKey,
        }, ct);
        if (started.IsFailure)
        {
            return started.Error!;
        }

        return new ChatTurnStarted(started.Value.Run, started.Value.Session!.Value, found, started.Value.Principal);
    }

    // A message to a session whose run is parked: the answer to its one question, written into the transcript as the user's message of that run.
    // It starts no run, so the runner does not admit it: it is admitted here under the limits of a turn that starts one (L08, section 6).
    private async Task<Result<ChatTurnStarted>> AnswerAsync(App app, Caller caller, Principal principal, Session session, RunId run, ChatTurnRequest turn, CancellationToken ct)
    {
        if (await AppRunner.AdmitAsync(limiter, app.Id, caller, ct) is { } limited)
        {
            return limited;
        }

        var reader = AppRunner.AppPrincipal(app);
        var info = await components.GetRunAsync(reader, run, ct);
        if (info is null || !WaitingStatuses.Contains(info.Status))
        {
            return StudioErrors.Create(StudioErrors.SessionBusy, "The session is busy with another run.");
        }

        var pending = await components.GetPendingAsync(reader, run, ct);
        if (pending is not [{ Kind: PendingKind.Question } question])
        {
            return StudioErrors.Create(StudioErrors.SessionWaiting, pending.Count == 0
                ? "The session's run is waiting, and not for a message."
                : "The session's run waits for an approval or for more than one answer; decide it in the inbox.");
        }

        if (turn.Attachments.Count > 0)
        {
            return ChatErrors.Field("attachments", "An answer to the run's question carries no attachments.");
        }

        // A form's answer is its fields; any other question's is the text.
        var values = turn.Fields.EnumerateObject().Any() ? turn.Fields.Clone() : JsonSerializer.SerializeToElement(turn.Text.Trim());
        var actor = principal.Permissions.Contains("runs.answer") ? principal : reader;
        await components.AnswerAsync(actor, run, question.Id, values, ct);
        await sessions.AppendOnceAsync(app.Workspace, new Message(Guid.CreateVersion7(time.GetUtcNow()), session.Id, "user", turn.Text.Trim()) { Run = run }, ct);
        return new ChatTurnStarted(run, session.Id, app, principal) { Answered = question.Id };
    }

    /// <summary>Cancels the run that holds a session of the caller's; nothing when none holds it.</summary>
    public async Task<Result<Session>> CancelAsync(Caller caller, string app, Guid session, CancellationToken ct)
    {
        var found = await SessionAsync(caller, app, session, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (current, principal, value) = found.Value;
        if (value.BusyRun is { } busy)
        {
            // The session's person may stop its run: the component is asked as the app where they lack the permission.
            var actor = principal.Permissions.Contains("runs.cancel") ? principal : AppRunner.AppPrincipal(current).WithPermissions(["runs.cancel"]);
            await components.CancelAsync(actor, new RunId(busy), "The person stopped the answer.", ct);
        }

        return value;
    }

    /// <summary>A page of a session's transcript, oldest first.</summary>
    public async Task<Result<Page<Message>>> MessagesAsync(Caller caller, string app, Guid session, string? cursor, int limit, CancellationToken ct)
    {
        var found = await SessionAsync(caller, app, session, ct);
        return found.IsFailure ? found.Error! : await conversations.ReadPageAsync(found.Value.App.Workspace, session, cursor, limit, ct);
    }

    /// <summary>Rates an answer of a session of the caller's (<c>up</c>, <c>down</c>), or takes the rating back (<c>none</c>).</summary>
    public async Task<Result<(Guid Message, int? Rating, string? Comment)>> FeedbackAsync(Caller caller, string app, Guid session, Guid message, string? rating, string? comment,
        CancellationToken ct)
    {
        int? value = rating switch
        {
            "up" => 1,
            "down" => -1,
            "none" => null,
            _ => 0,
        };
        if (value == 0)
        {
            return ChatErrors.Field("rating", "The rating is up, down or none.");
        }

        if (comment is { Length: > MaximumCommentLength })
        {
            return ChatErrors.Field("comment", $"A comment has at most {MaximumCommentLength} characters.");
        }

        var found = await SessionAsync(caller, app, session, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        return await conversations.SetFeedbackAsync(found.Value.App.Workspace, session, message, value, comment, ct)
            ? (message, value, value is null || string.IsNullOrWhiteSpace(comment) ? null : comment.Trim())
            : StudioErrors.Create(StudioErrors.NotFound, "The session has no answer of that identifier.");
    }

    /// <summary>Renames or pins a session of the caller's.</summary>
    public async Task<Result<Session>> ChangeAsync(Caller caller, string app, Guid session, string? title, bool? pinned, CancellationToken ct)
    {
        if (title is not null && (string.IsNullOrWhiteSpace(title) || title.Trim().Length > PostgreSqlConversationStore.MaximumTitleLength))
        {
            return ChatErrors.Field("title", $"A title has 1 to {PostgreSqlConversationStore.MaximumTitleLength} characters.");
        }

        var found = await SessionAsync(caller, app, session, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var workspace = found.Value.App.Workspace;
        if (title is not null)
        {
            await conversations.RenameAsync(workspace, session, title, ct);
        }

        if (pinned is { } pin)
        {
            await conversations.PinAsync(workspace, session, pin, ct);
        }

        return (await sessions.GetAsync(workspace, session, ct))!;
    }

    /// <summary>Deletes a session of the caller's that no run holds: the component's session first, through the agent plane, then the transcript,
    /// the attachments and their blobs.</summary>
    public async Task<Result<Session>> DeleteAsync(Caller caller, string app, Guid session, CancellationToken ct)
    {
        var found = await SessionAsync(caller, app, session, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        return await DeleteSessionAsync(found.Value.Session, ct);
    }

    /// <summary>Deletes a session that no run holds, as a person's or the retention job's deletion.</summary>
    public async Task<Result<Session>> DeleteSessionAsync(Session session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.BusyRun is not null)
        {
            return StudioErrors.Create(StudioErrors.SessionBusy, "A run holds the session; cancel it first.");
        }

        if (session.ComponentSession is { } component)
        {
            await agents.DeleteSessionAsync(DeletionPrincipal(session.Workspace), component, ct);
        }

        var (outcome, _) = await conversations.DeleteAsync(session.Workspace, session.Id, ct);
        return outcome switch
        {
            SessionDeletion.Busy => StudioErrors.Create(StudioErrors.SessionBusy, "A run holds the session; cancel it first."),
            SessionDeletion.NotFound => StudioErrors.Create(StudioErrors.NotFound, "There is no such session."),
            _ => session,
        };
    }

    /// <summary>Who deletes a session's data in Prism-Agents: Studio's retention, which may delete data and nothing else (L08, section 3.3).</summary>
    public static Principal DeletionPrincipal(WorkspaceId workspace) =>
        new Principal(workspace, "system:retention", PrincipalKind.System).WithPermissions(PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem("retention", c)));

    /// <summary>Uploads a file for the caller's turns in the app, within the app's type and size limits.</summary>
    public async Task<Result<ChatAttachment>> UploadAsync(Caller caller, string app, string? name, string? mediaType, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        var opened = await OpenAsync(caller, app, ct);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var (found, _, party) = opened.Value;
        var rules = ChatSettings.Of(found).Attachments;
        if (!rules.Enabled)
        {
            return new Error(ChatErrors.AttachmentRefused, "This chat takes no attachments.", ErrorKind.Unprocessable);
        }

        var fileName = Path.GetFileName((name ?? string.Empty).Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255)
        {
            return ChatErrors.Field("file", "Give the file's name, with its extension, of at most 255 characters.");
        }

        var type = string.IsNullOrWhiteSpace(mediaType) ? "application/octet-stream" : mediaType.Split(';')[0].Trim().ToLowerInvariant();
        if (!rules.Allows(type))
        {
            return new Error(ChatErrors.AttachmentRefused, $"This chat does not take files of the type {type}.", ErrorKind.Unprocessable);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > rules.MaxBytes)
            {
                return new Error(ChatErrors.AttachmentTooLarge, $"An attachment of this chat has at most {rules.MaxBytes} bytes.", ErrorKind.TooLarge);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), ct);
        }

        if (buffer.Length == 0)
        {
            return ChatErrors.Field("file", "The file is empty.");
        }

        var bytes = buffer.ToArray();
        var attachment = new ChatAttachment(Guid.CreateVersion7(time.GetUtcNow()), found.Workspace, found.Id, party, fileName, type, bytes.LongLength,
            PostgreSqlAttachmentStore.HashOf(bytes))
        { CreatedAt = time.GetUtcNow() };
        await attachments.AddAsync(attachment, bytes, ct);
        return attachment;
    }
}

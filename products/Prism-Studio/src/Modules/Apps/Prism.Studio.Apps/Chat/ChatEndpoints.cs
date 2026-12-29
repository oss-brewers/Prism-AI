using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Chat;

/// <summary>A file of a turn, by the identifier its upload gave (L09, section 3.1).</summary>
/// <param name="Blob">The attachment's identifier.</param>
/// <param name="Name">Its name, as the client shows it.</param>
public sealed record ChatTurnAttachment(string Blob, string? Name);

/// <summary>The body of <c>POST …/sessions/{session}/messages</c> (L09, section 3.1).</summary>
public sealed record ChatTurnBody
{
    /// <summary>What the person wrote.</summary>
    public string? Text { get; init; }

    /// <summary>The files it carries, each uploaded first to <c>…/attachments</c>.</summary>
    public IReadOnlyList<ChatTurnAttachment>? Attachments { get; init; }

    /// <summary>The fields asked before the first turn, or a form's answer.</summary>
    public JsonElement Fields { get; init; }
}

/// <summary>The answer of a turn with <c>Accept: application/json</c>: where its events are.</summary>
/// <param name="RunId">The run.</param>
/// <param name="SessionId">The session.</param>
/// <param name="Events">The run's events.</param>
public sealed record ChatTurnAccepted(string RunId, Guid SessionId, string Events);

/// <summary>A session as the chat lists it.</summary>
public sealed record ChatSessionView
{
    /// <summary>The session.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its title: its person's, the one made after its first turn, or "New conversation".</summary>
    public required string Title { get; init; }

    /// <summary>When it started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When its last message was written.</summary>
    public required DateTimeOffset LastMessageAt { get; init; }

    /// <summary>Whether a run holds it.</summary>
    public required ChatSessionStatus State { get; init; }

    /// <summary>Whether it is pinned.</summary>
    public required bool Pinned { get; init; }

    /// <summary>How many messages it has.</summary>
    public required int MessageCount { get; init; }
}

/// <summary>Whether a run holds a session.</summary>
public enum ChatSessionStatus
{
    /// <summary>No run holds it.</summary>
    Idle,

    /// <summary>A run holds it and is running.</summary>
    Running,

    /// <summary>A run holds it and waits: for an answer, an approval or a person.</summary>
    Waiting,
}

/// <summary>Who wrote a message of a transcript.</summary>
public enum ChatMessageRole
{
    /// <summary>The person.</summary>
    User,

    /// <summary>The app's answer.</summary>
    Assistant,

    /// <summary>What the run asked, or why it ended without an answer.</summary>
    Notice,

    /// <summary>A system message.</summary>
    System,
}

/// <summary>A file a message carries.</summary>
/// <param name="Blob">The attachment's identifier.</param>
/// <param name="Name">Its name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its size.</param>
public sealed record ChatAttachmentView(string Blob, string Name, string MediaType, long SizeBytes);

/// <summary>A person's rating of an answer.</summary>
/// <param name="Rating"><c>up</c> or <c>down</c>.</param>
/// <param name="Comment">What they said with it.</param>
public sealed record ChatFeedbackView(string Rating, string? Comment);

/// <summary>A message of a transcript, as <c>GET …/messages</c> gives it.</summary>
public sealed record ChatMessageView
{
    /// <summary>The message.</summary>
    public required Guid Id { get; init; }

    /// <summary>Who wrote it.</summary>
    public required ChatMessageRole Role { get; init; }

    /// <summary>Its text, without citation markers.</summary>
    public required string Text { get; init; }

    /// <summary>When it was written.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>The run it belongs to.</summary>
    public string? RunId { get; init; }

    /// <summary>The files it carries.</summary>
    public IReadOnlyList<ChatAttachmentView>? Attachments { get; init; }

    /// <summary>An answer's citations, as its run gave them.</summary>
    public JsonElement? Citations { get; init; }

    /// <summary>The person's rating of an answer.</summary>
    public ChatFeedbackView? Feedback { get; init; }

    /// <summary>Follow-up questions suggested after an answer.</summary>
    public IReadOnlyList<string>? Suggestions { get; init; }
}

/// <summary>A page of sessions.</summary>
/// <param name="Items">The sessions.</param>
/// <param name="NextCursor">The next page's cursor; left out on the last.</param>
public sealed record ChatSessionPage(IReadOnlyList<ChatSessionView> Items, string? NextCursor);

/// <summary>A page of a transcript.</summary>
/// <param name="Items">The messages.</param>
/// <param name="NextCursor">The next page's cursor; left out on the last.</param>
public sealed record ChatMessagePage(IReadOnlyList<ChatMessageView> Items, string? NextCursor);

/// <summary>The body of <c>PATCH …/sessions/{session}</c>.</summary>
public sealed record ChatSessionChange
{
    /// <summary>A new title; left out to keep it.</summary>
    public string? Title { get; init; }

    /// <summary>Whether it is pinned; left out to keep it.</summary>
    public bool? Pinned { get; init; }
}

/// <summary>The body of <c>POST …/sessions/{session}/feedback</c>.</summary>
public sealed record ChatFeedbackBody
{
    /// <summary>The answer.</summary>
    public required Guid MessageId { get; init; }

    /// <summary><c>up</c>, <c>down</c>, or <c>none</c> to take a rating back.</summary>
    public required string Rating { get; init; }

    /// <summary>What the person says with it.</summary>
    public string? Comment { get; init; }
}

/// <summary>A rating as it was kept.</summary>
/// <param name="Id">The answer.</param>
/// <param name="Rating"><c>up</c>, <c>down</c> or <c>none</c>.</param>
/// <param name="Comment">The comment kept with it.</param>
public sealed record ChatFeedbackResult(Guid Id, string Rating, string? Comment);

/// <summary>An uploaded attachment, for a turn's <c>attachments</c>.</summary>
/// <param name="Blob">Its identifier, which a turn names.</param>
/// <param name="Name">Its name.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="MediaType">Its media type.</param>
public sealed record ChatAttachmentUploaded(string Blob, string Name, long SizeBytes, string MediaType);

/// <summary>The form of <c>POST …/attachments</c>: the file as <c>file</c>.</summary>
/// <param name="File">The file.</param>
public sealed record ChatUploadForm(IFormFile File);

/// <summary>The chat routes of a workspace (T9.1; design 08, section 2.4; L09, section 3.1).</summary>
public sealed class ChatEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var chat = endpoints.MapWorkspaceGroup("apps/{app}", "Chat");
        chat.MapGet("/sessions", (string app, string? cursor, int? limit, ChatRoutes routes, CancellationToken ct) => routes.ListAsync(app, cursor, limit, ct))
            .WithName("ListChatSessions").WithSummary("The caller's sessions of a chat app: pinned first, then the most recent.")
            .Produces<ChatSessionPage>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        chat.MapPatch("/sessions/{session:guid}", (string app, Guid session, [FromBody] ChatSessionChange? body, ChatRoutes routes, CancellationToken ct) =>
                routes.ChangeAsync(app, session, body, ct))
            .WithName("ChangeChatSession").WithSummary("Renames or pins a session of the caller's.")
            .Produces<ChatSessionView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        chat.MapDelete("/sessions/{session:guid}", (string app, Guid session, ChatRoutes routes, CancellationToken ct) => routes.DeleteAsync(app, session, ct))
            .WithName("DeleteChatSession").WithSummary("Deletes a session of the caller's, with its transcript, its attachments and the component's session.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        chat.MapGet("/sessions/{session:guid}/messages", (string app, Guid session, string? cursor, int? limit, ChatRoutes routes, CancellationToken ct) =>
                routes.MessagesAsync(app, session, cursor, limit, ct))
            .WithName("ListChatMessages").WithSummary("A page of a session's transcript, oldest first.")
            .Produces<ChatMessagePage>().ProducesProblem(StatusCodes.Status404NotFound);
        chat.MapPost("/sessions/{session}/messages", (HttpContext http, string app, string session, [FromBody] ChatTurnBody? body, ChatRoutes routes, CancellationToken ct) =>
                routes.TurnAsync(http, app, session, body, ct))
            .WithName("SendChatMessage").WithSummary("A turn of a chat (the session may be new): the run's event stream, or 202 with Accept: application/json.")
            .Produces(StatusCodes.Status200OK, contentType: SseWriter.ContentType).Produces<ChatTurnAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        chat.MapPost("/sessions/{session:guid}:cancel", (string app, Guid session, ChatRoutes routes, CancellationToken ct) => routes.CancelAsync(app, session, ct))
            .WithName("CancelChatSession").WithSummary("Stops the run that holds a session of the caller's.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        chat.MapPost("/sessions/{session:guid}/feedback", (string app, Guid session, [FromBody] ChatFeedbackBody? body, ChatRoutes routes, CancellationToken ct) =>
                routes.FeedbackAsync(app, session, body, ct))
            .WithName("RateChatAnswer").WithSummary("Rates an answer of a session of the caller's, or takes the rating back.")
            .Produces<ChatFeedbackResult>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        chat.MapPost("/attachments", (HttpRequest request, string app, ChatRoutes routes, CancellationToken ct) => routes.UploadAsync(request, app, ct))
            .WithName("UploadChatAttachment").WithSummary("Uploads a file, within the app's type and size limits, for the caller's next turn.")
            .Accepts<ChatUploadForm>("multipart/form-data")
            .Produces<ChatAttachmentUploaded>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }
}

/// <summary>The handlers of the chat routes: each resolves the caller from the request's workspace and leaves the rest to <see cref="ChatService"/>.</summary>
public sealed class ChatRoutes(IWorkspaceContext workspace, ChatService chat, RunStreams streams, StreamLimits limits, LeaveCanceller leaving,
    IHostApplicationLifetime lifetime, TimeProvider time)
{
    /// <summary>The title of a session that has none yet.</summary>
    public const string Untitled = "New conversation";

    /// <summary>The caller of a workspace route (L07, section 8): a key, an embed token or a member.</summary>
    public static Caller CallerOf(IWorkspaceContext workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var principal = workspace.RequirePrincipal();
        return workspace.IsKey ? new Caller(CallerKind.ApiKey, principal) { KeyScope = workspace.KeyApps }
            : workspace.IsEmbed ? new Caller(CallerKind.Embed, principal) { KeyScope = workspace.KeyApps }
            : new Caller(CallerKind.Member, principal);
    }

    private Caller Caller => CallerOf(workspace);

    /// <summary><c>GET …/apps/{app}/sessions</c>.</summary>
    public async Task<IResult> ListAsync(string app, string? cursor, int? limit, CancellationToken ct)
    {
        var page = await chat.ListAsync(Caller, app, cursor, limit ?? 50, ct);
        return page.IsFailure
            ? page.Error!.ToProblem()
            : Results.Ok(new ChatSessionPage([.. page.Value.Items.Select(s => View(s.Session, s.State))], page.Value.NextCursor));
    }

    /// <summary><c>PATCH …/apps/{app}/sessions/{session}</c>.</summary>
    public async Task<IResult> ChangeAsync(string app, Guid session, ChatSessionChange? body, CancellationToken ct)
    {
        if (body is null || (body.Title is null && body.Pinned is null))
        {
            return ChatErrors.Field("title", "Give a title or pinned.").ToProblem();
        }

        var changed = await chat.ChangeAsync(Caller, app, session, body.Title, body.Pinned, ct);
        return changed.IsFailure ? changed.Error!.ToProblem() : Results.Ok(View(changed.Value, changed.Value.BusyRun is null ? "idle" : "running"));
    }

    /// <summary><c>DELETE …/apps/{app}/sessions/{session}</c>.</summary>
    public async Task<IResult> DeleteAsync(string app, Guid session, CancellationToken ct)
    {
        var deleted = await chat.DeleteAsync(Caller, app, session, ct);
        return deleted.IsFailure ? deleted.Error!.ToProblem() : Results.NoContent();
    }

    /// <summary><c>GET …/apps/{app}/sessions/{session}/messages</c>.</summary>
    public async Task<IResult> MessagesAsync(string app, Guid session, string? cursor, int? limit, CancellationToken ct)
    {
        var page = await chat.MessagesAsync(Caller, app, session, cursor, limit ?? 50, ct);
        return page.IsFailure ? page.Error!.ToProblem() : Results.Ok(new ChatMessagePage([.. page.Value.Items.Select(View)], page.Value.NextCursor));
    }

    /// <summary><c>POST …/apps/{app}/sessions/{session}/messages</c>: the run's event stream, whose first event names the run and the session; or
    /// <c>202</c> with where the events are, for a caller that accepts JSON.</summary>
    public async Task<IResult> TurnAsync(HttpContext http, string app, string session, ChatTurnBody? body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var read = ReadTurn(http, session, body);
        if (read.IsFailure)
        {
            return read.Error!.ToProblem();
        }

        var started = await chat.TurnAsync(Caller, app, read.Value.Session, read.Value.Turn, ct);
        if (started.IsFailure)
        {
            return started.Error!.ToProblem();
        }

        var events = $"/api/v1/workspaces/{http.Request.RouteValues[EndpointModuleExtensions.WorkspaceRouteValue]}/runs/{Uri.EscapeDataString(started.Value.Run.Value)}/events";
        return await RespondAsync(http, started.Value, events, workspace.RequirePrincipal().Subject, ct);
    }

    /// <summary>A turn as a request gives it: the session (<c>new</c>, or a session's identifier), the attachments by the identifiers their uploads
    /// gave, and the caller's <c>Idempotency-Key</c>.</summary>
    public static Result<(Guid? Session, ChatTurnRequest Turn)> ReadTurn(HttpContext http, string? session, ChatTurnBody? body)
    {
        ArgumentNullException.ThrowIfNull(http);
        Guid? sessionId = null;
        if (session is not null && !string.Equals(session, "new", StringComparison.Ordinal))
        {
            if (!Guid.TryParse(session, out var parsed))
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such session.");
            }

            sessionId = parsed;
        }

        var files = new List<Guid>();
        foreach (var attachment in body?.Attachments ?? [])
        {
            if (!Guid.TryParse(attachment.Blob, out var id))
            {
                return ChatErrors.Field("attachments", "An attachment is named by the blob its upload gave.");
            }

            files.Add(id);
        }

        var key = http.Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 } k ? k : null;
        if (key is { Length: > 200 })
        {
            return ChatErrors.Field("Idempotency-Key", "An Idempotency-Key is at most 200 characters.");
        }

        return (sessionId, new ChatTurnRequest(body?.Text ?? string.Empty)
        {
            Attachments = files,
            Fields = body?.Fields.ValueKind is JsonValueKind.Object ? body.Fields : Plans.PlanJson.EmptyObject,
            IdempotencyKey = key,
        });
    }

    /// <summary>The answer of a started turn: <c>202</c> with where its events are for a caller that accepts JSON, and otherwise the run's event
    /// stream, counted against the streams that <paramref name="owner"/> may hold open.</summary>
    public async Task<IResult> RespondAsync(HttpContext http, ChatTurnStarted turn, string events, string owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(turn);
        var accept = http.Request.Headers.Accept.ToString();
        if (accept.Contains("application/json", StringComparison.OrdinalIgnoreCase) && !accept.Contains(SseWriter.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Accepted(events, new ChatTurnAccepted(turn.Run.Value, turn.Session, events));
        }

        return await StreamAsync(http, turn, null, owner, ct);
    }

    /// <summary>A turn's run as a chat shows it (<see cref="Shape"/>), from after the event the client last had, as an event stream; a chat with
    /// <c>cancelOnLeave</c> cancels the run once every stream of it has closed, unless one comes back.</summary>
    public async Task<IResult> StreamAsync(HttpContext http, ChatTurnStarted turn, string? lastEventId, string owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(turn);
        using var place = limits.TryEnter(owner, out var refusal);
        if (place is null)
        {
            return refusal!.ToProblem();
        }

        var attached = await leaving.AttachAsync(turn.App, turn.Run, ct);
        try
        {
            var source = streams.Open(turn.Principal, turn.Run, lastEventId, ct);
            await SseWriter.StreamAsync(http.Response, Shape(source, turn, ChatSettings.Of(turn.App), ct), time, lifetime.ApplicationStopping, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The person left; a chat with cancelOnLeave cancels the run unless they come back.
        }
        finally
        {
            if (attached is not null)
            {
                await attached.DisposeAsync();
            }
        }

        return Results.Empty;
    }

    /// <summary>The events a chat shows (L09, section 4): <c>run.started</c> names the session; reasoning and tool calls only where the app shows
    /// them; and for a message that answered the run's question, a transient <c>input.received</c> and then what came after the question.</summary>
    public static async IAsyncEnumerable<StudioEvent> Shape(IAsyncEnumerable<StudioEvent> source, ChatTurnStarted turn, ChatSettings settings,
        [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(turn);
        ArgumentNullException.ThrowIfNull(settings);
        var passed = turn.Answered is null;
        if (!passed)
        {
            yield return new StudioEvent(string.Empty, "input.received", JsonSerializer.SerializeToElement(new { requestId = turn.Answered, runId = turn.Run.Value, sessionId = turn.Session }));
        }

        await foreach (var item in source.WithCancellation(ct))
        {
            if (!passed)
            {
                passed = item.Type == "input.requested" && item.Data.ValueKind == JsonValueKind.Object && item.Data.TryGetProperty("requestId", out var request)
                    && request.GetString() == turn.Answered;
                continue;
            }

            if ((item.Type == "reasoning.delta" && !settings.ShowReasoning) || (item.Type.StartsWith("tool.", StringComparison.Ordinal) && !settings.ShowToolCalls))
            {
                continue;
            }

            yield return item.Type == "run.started" ? item with { Data = WithSession(item.Data, turn.Session) } : item;
        }
    }

    private static JsonElement WithSession(JsonElement data, Guid session)
    {
        var node = data.ValueKind == JsonValueKind.Object ? System.Text.Json.Nodes.JsonObject.Create(data)! : [];
        node["sessionId"] = session.ToString();
        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary><c>POST …/apps/{app}/sessions/{session}:cancel</c>.</summary>
    public async Task<IResult> CancelAsync(string app, Guid session, CancellationToken ct)
    {
        var cancelled = await chat.CancelAsync(Caller, app, session, ct);
        return cancelled.IsFailure ? cancelled.Error!.ToProblem() : Results.NoContent();
    }

    /// <summary><c>POST …/apps/{app}/sessions/{session}/feedback</c>.</summary>
    public async Task<IResult> FeedbackAsync(string app, Guid session, ChatFeedbackBody? body, CancellationToken ct)
    {
        if (body is null || body.MessageId == Guid.Empty)
        {
            return ChatErrors.Field("messageId", "Name the answer by messageId.").ToProblem();
        }

        var kept = await chat.FeedbackAsync(Caller, app, session, body.MessageId, body.Rating, body.Comment, ct);
        return kept.IsFailure
            ? kept.Error!.ToProblem()
            : Results.Created((string?)null, new ChatFeedbackResult(kept.Value.Message, kept.Value.Rating switch { 1 => "up", -1 => "down", _ => "none" }, kept.Value.Comment));
    }

    /// <summary><c>POST …/apps/{app}/attachments</c>: the form's <c>file</c>.</summary>
    public Task<IResult> UploadAsync(HttpRequest request, string app, CancellationToken ct) => UploadAsync(request, Caller, app, ct);

    /// <summary>An upload of the form's <c>file</c> by a caller, for their next turn in the app.</summary>
    public async Task<IResult> UploadAsync(HttpRequest request, Caller caller, string app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.HasFormContentType)
        {
            return ChatErrors.Field("file", "Send the file as multipart/form-data, in the part file.").ToProblem();
        }

        var form = await request.ReadFormAsync(ct);
        if (form.Files.GetFile("file") is not { } file)
        {
            return ChatErrors.Field("file", "Send the file as multipart/form-data, in the part file.").ToProblem();
        }

        await using var content = file.OpenReadStream();
        var uploaded = await chat.UploadAsync(caller, app, file.FileName, file.ContentType, content, ct);
        return uploaded.IsFailure
            ? uploaded.Error!.ToProblem()
            : Results.Created((string?)null, new ChatAttachmentUploaded(uploaded.Value.Id.ToString(), uploaded.Value.Name, uploaded.Value.SizeBytes, uploaded.Value.MediaType));
    }

    /// <summary>A session's view.</summary>
    public static ChatSessionView View(Session session, string state)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new ChatSessionView
        {
            Id = session.Id,
            Title = session.Title ?? Untitled,
            StartedAt = session.CreatedAt,
            LastMessageAt = session.LastActivityAt,
            State = state switch { "waiting" => ChatSessionStatus.Waiting, "running" => ChatSessionStatus.Running, _ => ChatSessionStatus.Idle },
            Pinned = session.Pinned,
            MessageCount = session.MessageCount,
        };
    }

    /// <summary>A message's view.</summary>
    public static ChatMessageView View(Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new ChatMessageView
        {
            Id = message.Id,
            Role = message.Role switch
            {
                "user" => ChatMessageRole.User,
                "assistant" => ChatMessageRole.Assistant,
                "system" => ChatMessageRole.System,
                _ => ChatMessageRole.Notice,
            },
            Text = message.Text,
            At = message.CreatedAt,
            RunId = message.Run?.Value,
            Attachments = message.Attachments.Count == 0 ? null : [.. message.Attachments.Select(a => new ChatAttachmentView(a.Id, a.Name, a.MediaType, a.SizeBytes))],
            Citations = message.Citations,
            Feedback = message.Feedback is { } rating ? new ChatFeedbackView(rating > 0 ? "up" : "down", message.FeedbackComment) : null,
            Suggestions = message.Suggestions.Count == 0 ? null : message.Suggestions,
        };
    }
}

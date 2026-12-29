using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Limits;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Public;

/// <summary>A shared or embedded chat app as its page shows it (T9.2): nothing of the workspace beyond the app.</summary>
public sealed record PublicAppView
{
    /// <summary>The app's name.</summary>
    public required string Name { get; init; }

    /// <summary>What the chat opens with.</summary>
    public string? Greeting { get; init; }

    /// <summary>Prompts offered before the first turn.</summary>
    public IReadOnlyList<string>? SuggestedPrompts { get; init; }

    /// <summary>The fields asked before the first turn.</summary>
    public IReadOnlyList<ChatField>? Fields { get; init; }

    /// <summary>The site's colours, by slot (<c>brand</c>), each <c>#rrggbb</c>.</summary>
    public IReadOnlyDictionary<string, string>? Theme { get; init; }

    /// <summary>What may be attached.</summary>
    public required AttachmentRules Attachments { get; init; }

    /// <summary>The app's kind: <c>chat</c>, or <c>search</c> for a search page (T10.6), whose searches are <c>GET …/search?q=</c>.</summary>
    public string Kind { get; init; } = "chat";
}

/// <summary>The body of <c>POST /public/apps/{token}/messages</c>: a turn, as in L09, section 3.1, with its session in the body.</summary>
public sealed record PublicTurnBody
{
    /// <summary>What the visitor wrote.</summary>
    public string? Text { get; init; }

    /// <summary>The files it carries, each uploaded first to <c>…/attachments</c>.</summary>
    public IReadOnlyList<ChatTurnAttachment>? Attachments { get; init; }

    /// <summary>The fields asked before the first turn, or a form's answer.</summary>
    public JsonElement Fields { get; init; }

    /// <summary>The visitor's session to continue; a new one when left out.</summary>
    public string? Session { get; init; }
}

/// <summary>Where the launcher script is and the hash a site's <c>integrity</c> attribute names.</summary>
/// <param name="Src">The script's address on this host.</param>
/// <param name="Integrity">Its hash, <c>sha384-…</c>.</param>
public sealed record LauncherView(string Src, string Integrity);

/// <summary>The launcher script a host site loads (T9.2), read once from the module's resources, with the hash of its exact bytes.</summary>
public sealed class PublicLauncher
{
    /// <summary>The script's address.</summary>
    public const string Path = "/api/v1/public/launcher.js";

    /// <summary>The launcher.</summary>
    public PublicLauncher()
    {
        using var stream = typeof(PublicLauncher).Assembly.GetManifestResourceStream("Prism.Studio.Apps.Public.launcher.js")
            ?? throw new InvalidOperationException("The launcher script is not among the module's resources.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        Script = copy.ToArray();
        Integrity = "sha384-" + Convert.ToBase64String(SHA384.HashData(Script));
    }

    /// <summary>The script's bytes, as served.</summary>
    public byte[] Script { get; }

    /// <summary>The hash of <see cref="Script"/> for a site's <c>integrity</c> attribute.</summary>
    public string Integrity { get; }
}

/// <summary>The public routes of shared and embedded apps (T9.2; design 08, section 2.4; L07, section 8; L08, section 1.2):
/// <c>/api/v1/public/apps/{token}/…</c>, which the embedded page and a site's own page call with an embed token. The workspace's request pipeline
/// has found the token, checked the request's origin and opened the token's scope (<c>PublicAppMiddleware</c>) by the time a handler runs; a
/// handler reaches the token's one app, as a visitor of it, and nothing else. And the launcher script a host site loads.</summary>
public sealed class PublicEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var app = endpoints.MapApiGroup("public/apps/{token}", "Public").Protected();
        app.MapGet("/", (HttpContext http, string token, PublicRoutes routes, CancellationToken ct) => routes.DescribeAsync(http, token, ct))
            .WithName("GetPublicApp").WithSummary("The app an embed token opens, as its page shows it; the visitor's cookie is set.")
            .Produces<PublicAppView>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        app.MapPost("/messages", (HttpContext http, string token, [FromBody] PublicTurnBody? body, PublicRoutes routes, CancellationToken ct) =>
                routes.TurnAsync(http, token, body, ct))
            .WithName("SendPublicMessage").WithSummary("A visitor's turn (the session may be left out for a new one): the run's event stream, or 202 with Accept: application/json.")
            .Produces(StatusCodes.Status200OK, contentType: SseWriter.ContentType).Produces<ChatTurnAccepted>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
        app.MapPost("/attachments", (HttpContext http, string token, PublicRoutes routes, CancellationToken ct) => routes.UploadAsync(http, token, ct))
            .WithName("UploadPublicAttachment").WithSummary("Uploads a file, within the app's type and size limits, for the visitor's next turn.")
            .Accepts<ChatUploadForm>("multipart/form-data")
            .Produces<ChatAttachmentUploaded>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status429TooManyRequests);
        app.MapGet("/sessions", (HttpContext http, string? cursor, int? limit, PublicRoutes routes, CancellationToken ct) => routes.SessionsAsync(http, cursor, limit, ct))
            .WithName("ListPublicSessions").WithSummary("The visitor's own sessions of the app, pinned first, then the most recent.")
            .Produces<ChatSessionPage>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status429TooManyRequests);
        app.MapGet("/sessions/{session:guid}/messages", (HttpContext http, Guid session, string? cursor, int? limit, PublicRoutes routes, CancellationToken ct) =>
                routes.MessagesAsync(http, session, cursor, limit, ct))
            .WithName("ListPublicMessages").WithSummary("A page of a visitor's own session's transcript, oldest first.")
            .Produces<ChatMessagePage>().ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status404NotFound);
        app.MapPost("/sessions/{session:guid}/feedback", (HttpContext http, Guid session, [FromBody] ChatFeedbackBody? body, PublicRoutes routes, CancellationToken ct) =>
                routes.FeedbackAsync(http, session, body, ct))
            .WithName("RatePublicAnswer").WithSummary("Rates an answer of a visitor's own session, or takes the rating back.")
            .Produces<ChatFeedbackResult>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        app.MapPost("/sessions/{session:guid}:cancel", (HttpContext http, Guid session, PublicRoutes routes, CancellationToken ct) => routes.CancelAsync(http, session, ct))
            .WithName("CancelPublicSession").WithSummary("Stops the run that holds a visitor's own session.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status404NotFound);
        app.MapGet("/runs/{run}/events", (HttpContext http, string token, string run, PublicRoutes routes, CancellationToken ct) => routes.EventsAsync(http, token, run, ct))
            .WithName("FollowPublicRun").WithSummary("Attaches again to the events of a run of a visitor's own session, after Last-Event-ID.")
            .Produces(StatusCodes.Status200OK, contentType: SseWriter.ContentType).ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status404NotFound);

        var launcher = endpoints.MapApiGroup("public", "Public");
        launcher.MapGet("/launcher.js", (HttpContext http, PublicLauncher script) =>
            {
                var headers = http.Response.Headers;
                headers.CacheControl = "public, max-age=300";
                headers.AccessControlAllowOrigin = "*";
                headers["Cross-Origin-Resource-Policy"] = "cross-origin";
                headers.XContentTypeOptions = "nosniff";
                headers["X-Integrity"] = script.Integrity;
                return Results.Bytes(script.Script, "text/javascript; charset=utf-8");
            })
            .WithName("GetLauncherScript").WithSummary("The script a site loads to open an embedded chat; its integrity hash is in X-Integrity and at /public/launcher.")
            .Produces(StatusCodes.Status200OK, contentType: "text/javascript");
        launcher.MapGet("/launcher", (PublicLauncher script) => Results.Ok(new LauncherView(PublicLauncher.Path, script.Integrity)))
            .WithName("GetLauncher").WithSummary("Where the launcher script is, and the hash a site's integrity attribute names.")
            .Produces<LauncherView>();
    }
}

/// <summary>The handlers of the public routes: each opens the token's one app for the visitor of the request and leaves the rest to
/// <see cref="ChatService"/> and <see cref="ChatRoutes"/>. A visitor is made only by a route that may start something of theirs (the app's page, a
/// turn, an upload); the routes that read a visitor's sessions find nothing without one. Every route but a turn, which the app runner admits,
/// counts against the app's limits (L08, section 6).</summary>
public sealed class PublicRoutes(IWorkspaceContext workspace, ChatService chat, ChatRoutes chats, ISessionStore sessions, IRunLinkStore links, IWorkspaceStates states,
    PublicVisitors visitors, IRateLimiter? limiter = null, Search.SearchService? search = null)
{
    private static readonly Error NoSession = StudioErrors.Create(StudioErrors.NotFound, "There is no such session.");

    /// <summary>The app as its page shows it.</summary>
    public async Task<IResult> DescribeAsync(HttpContext http, string token, CancellationToken ct)
    {
        var opened = await OpenAsync(http, token, admit: true, ct);
        if (opened.IsFailure && opened.Error!.Code == StudioErrors.NotFound && search is not null && workspace.IsEmbed && workspace.KeyApps is [var appId])
        {
            // A search app's page (T10.6): its name; its searches are GET …/search.
            var searched = await search.OpenAsync(ChatRoutes.CallerOf(workspace), appId.ToString(), ct);
            return searched.IsFailure
                ? searched.Error!.ToProblem()
                : Results.Ok(new PublicAppView { Name = searched.Value!.App.Name, Kind = "search", Attachments = AttachmentRules.Default with { Enabled = false, MaxFiles = 0 } });
        }

        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var app = opened.Value.App;
        var settings = ChatSettings.Of(app);
        return Results.Ok(new PublicAppView
        {
            Name = app.Name,
            Greeting = settings.Greeting,
            SuggestedPrompts = settings.SuggestedPrompts.Count == 0 ? null : settings.SuggestedPrompts,
            Fields = settings.Fields.Count == 0 ? null : settings.Fields,
            Theme = settings.Theme.Count == 0 ? null : settings.Theme,
            Attachments = settings.Attachments,
        });
    }

    /// <summary>A visitor's turn: the run's stream, whose first event names the run and the session, or 202 with the public route of its events.</summary>
    public async Task<IResult> TurnAsync(HttpContext http, string token, PublicTurnBody? body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var read = ChatRoutes.ReadTurn(http, body?.Session, body is null ? null : new ChatTurnBody { Text = body.Text, Attachments = body.Attachments, Fields = body.Fields });
        if (read.IsFailure)
        {
            return read.Error!.ToProblem();
        }

        var opened = await OpenAsync(http, token, admit: false, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var started = await chat.TurnAsync(opened.Value.Caller, opened.Value.App.Id.ToString(), read.Value.Session, read.Value.Turn, ct);
        if (started.IsFailure)
        {
            return started.Error!.ToProblem();
        }

        var events = $"{PublicVisitors.RoutePrefix}{Uri.EscapeDataString(token)}/runs/{Uri.EscapeDataString(started.Value.Run.Value)}/events";
        return await chats.RespondAsync(http, started.Value, events, opened.Value.StreamOwner, ct);
    }

    /// <summary>An upload for the visitor's next turn.</summary>
    public async Task<IResult> UploadAsync(HttpContext http, string token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var opened = await OpenAsync(http, token, admit: true, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : await chats.UploadAsync(http.Request, opened.Value.Caller, opened.Value.App.Id.ToString(), ct);
    }

    /// <summary>The visitor's own sessions; none for a request without a visitor.</summary>
    public async Task<IResult> SessionsAsync(HttpContext http, string? cursor, int? limit, CancellationToken ct)
    {
        var opened = await OpenAsync(http, token: null, admit: true, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        if (opened.Value.Visitor is null)
        {
            return Results.Ok(new ChatSessionPage([], null));
        }

        var page = await chat.ListAsync(opened.Value.Caller, opened.Value.App.Id.ToString(), cursor, limit ?? 50, ct);
        return page.IsFailure
            ? page.Error!.ToProblem()
            : Results.Ok(new ChatSessionPage([.. page.Value.Items.Select(s => ChatRoutes.View(s.Session, s.State))], page.Value.NextCursor));
    }

    /// <summary>A page of a visitor's own session's transcript.</summary>
    public async Task<IResult> MessagesAsync(HttpContext http, Guid session, string? cursor, int? limit, CancellationToken ct)
    {
        var opened = await VisitorAsync(http, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var page = await chat.MessagesAsync(opened.Value.Caller, opened.Value.App.Id.ToString(), session, cursor, limit ?? 50, ct);
        return page.IsFailure ? page.Error!.ToProblem() : Results.Ok(new ChatMessagePage([.. page.Value.Items.Select(ChatRoutes.View)], page.Value.NextCursor));
    }

    /// <summary>A rating of an answer of a visitor's own session.</summary>
    public async Task<IResult> FeedbackAsync(HttpContext http, Guid session, ChatFeedbackBody? body, CancellationToken ct)
    {
        if (body is null || body.MessageId == Guid.Empty)
        {
            return ChatErrors.Field("messageId", "Name the answer by messageId.").ToProblem();
        }

        var opened = await VisitorAsync(http, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var kept = await chat.FeedbackAsync(opened.Value.Caller, opened.Value.App.Id.ToString(), session, body.MessageId, body.Rating, body.Comment, ct);
        return kept.IsFailure
            ? kept.Error!.ToProblem()
            : Results.Created((string?)null, new ChatFeedbackResult(kept.Value.Message, kept.Value.Rating switch { 1 => "up", -1 => "down", _ => "none" }, kept.Value.Comment));
    }

    /// <summary>Stops the run that holds a visitor's own session.</summary>
    public async Task<IResult> CancelAsync(HttpContext http, Guid session, CancellationToken ct)
    {
        var opened = await VisitorAsync(http, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var cancelled = await chat.CancelAsync(opened.Value.Caller, opened.Value.App.Id.ToString(), session, ct);
        return cancelled.IsFailure ? cancelled.Error!.ToProblem() : Results.NoContent();
    }

    /// <summary>The events of a run of a visitor's own session, after the event the client last had; any other run is not found.</summary>
    public async Task<IResult> EventsAsync(HttpContext http, string token, string run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var opened = await VisitorAsync(http, ct);
        if (opened.IsFailure)
        {
            return opened.Error!.ToProblem();
        }

        var (caller, app, principal, _) = opened.Value;
        var link = string.IsNullOrEmpty(run) || run.Length > 100 ? null : await links.GetAsync(app.Workspace, new RunId(run), ct);
        var session = link is { Session: { } id } && link.App == app.Id ? await sessions.GetAsync(app.Workspace, id, ct) : null;
        if (session is null || session.App != app.Id || session.Party != AppRunner.PartyOf(caller, principal))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such run.").ToProblem();
        }

        var lastEventId = http.Request.Headers["Last-Event-ID"].ToString() is { Length: > 0 } last ? last : null;
        return await chats.StreamAsync(http, new ChatTurnStarted(link!.Run, session.Id, app, principal), lastEventId, opened.Value.StreamOwner, ct);
    }

    private async Task<Result<Opened>> VisitorAsync(HttpContext http, CancellationToken ct)
    {
        var opened = await OpenAsync(http, token: null, admit: true, ct);
        return opened.IsSuccess && opened.Value.Visitor is null ? NoSession : opened;
    }

    // The token's one app for the request's visitor: made when the route gives a token to scope a new cookie to, found otherwise.
    private async Task<Result<Opened>> OpenAsync(HttpContext http, string? token, bool admit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!workspace.IsEmbed || workspace.KeyApps is not [var appId])
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid.");
        }

        var principal = workspace.RequirePrincipal();
        var prefix = principal.Subject["embed:".Length..];
        var visitor = token is null ? visitors.Find(http, prefix) : visitors.Ensure(http, token, prefix);
        var caller = ChatRoutes.CallerOf(workspace) with { Visitor = visitor };
        if (admit && limiter is not null)
        {
            var whole = await limiter.TryAcquireAsync(RateLimit.App, appId.ToString("N"), ct);
            if (!whole.Admitted)
            {
                return whole.ToError("of the app");
            }

            var one = await limiter.TryAcquireAsync(RateLimit.AppCaller, AppRunner.CallerLimitKey(appId, caller), ct);
            if (!one.Admitted)
            {
                return one.ToError("of the app by one visitor");
            }
        }

        var opened = await chat.OpenAsync(caller, appId.ToString(), ct);
        if (opened.IsFailure)
        {
            return opened.Error!;
        }

        var (app, runAs, _) = opened.Value;
        if (app.Disabled)
        {
            return StudioErrors.Create(StudioErrors.AppDisabled, "This app is not available.");
        }

        if (!await states.IsActiveAsync(app.Workspace, ct))
        {
            return StudioErrors.Create(StudioErrors.WorkspaceNotActive, "This app is not available.");
        }

        return new Opened(caller, app, runAs, visitor);
    }

    private sealed record Opened(Caller Caller, App App, Principal Principal, string? Visitor)
    {
        public string StreamOwner => "visitor:" + (Visitor ?? Caller.Principal.Subject);
    }
}

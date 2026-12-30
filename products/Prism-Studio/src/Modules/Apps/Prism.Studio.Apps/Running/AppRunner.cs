using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Running;

/// <summary>How a caller was authenticated (L07, section 8).</summary>
public enum CallerKind
{
    /// <summary>A member of the workspace, signed in.</summary>
    Member,

    /// <summary>An API key; a development key until service tokens arrive (T4.7).</summary>
    ApiKey,

    /// <summary>A builder running a test of a design.</summary>
    Builder,

    /// <summary>An embed token, which opens one app from the pages of its origins (T4.7).</summary>
    Embed,

    /// <summary>A schedule, a webhook or a domain event (T9.4): the run carries the app's own principal.</summary>
    Trigger,
    /// <summary>A person on a chat platform, through a channel (T9.6): a visitor of the app, or a member where the workspace linked the platform's
    /// directory.</summary>
    Channel,
}

/// <summary>Who asks for a run, as the request's authentication found them.</summary>
/// <param name="Kind">How they were authenticated.</param>
/// <param name="Principal">The member or builder; for a key, the workspace it belongs to and its identifier as subject.</param>
public sealed record Caller(CallerKind Kind, Principal Principal)
{
    /// <summary>The apps a key may run, besides apps whose access is by key; empty for every key app.</summary>
    public IReadOnlyList<Guid> KeyScope { get; init; } = [];

    /// <summary>The visitor of an embedded or shared app, by the identifier of their cookie or the embedding site's assertion (L07, section 2);
    /// their sessions are theirs while they hold it. Null for every other caller.</summary>
    public string? Visitor { get; init; }
}

/// <summary>An app by its identifier or its slug.</summary>
public sealed record AppRef(Guid? Id, string? Slug)
{
    /// <summary>By identifier.</summary>
    public static AppRef ById(Guid id) => new(id, null);

    /// <summary>By slug.</summary>
    public static AppRef BySlug(string slug) => new(null, slug);
}

/// <summary>What a caller gives a run.</summary>
/// <param name="Text">The user's message.</param>
public sealed record AppInput(string Text)
{
    /// <summary>Fields of a form, for a flow.</summary>
    public JsonElement Fields { get; init; } = Plans.PlanJson.EmptyObject;

    /// <summary>The chat's attachments the turn names (T9.1): each the caller's, for the app, and unbound or of this session. They are bound to the
    /// session and handed to the run as files.</summary>
    public IReadOnlyList<Guid> Attachments { get; init; } = [];

    /// <summary>The turns before this one, oldest first, for a run with no session (the OpenAI form, T9.5): each a <c>user</c> or <c>assistant</c>
    /// message.</summary>
    public IReadOnlyList<AppTurn> History { get; init; } = [];
}

/// <summary>A turn of a conversation the caller keeps itself.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Text">What was said.</param>
public sealed record AppTurn(string Role, string Text);

/// <summary>A request to run an app (L07, section 1).</summary>
public sealed record AppRunRequest(AppRef App, Caller Caller, AppInput Input)
{
    /// <summary>The session to continue; a new one when null.</summary>
    public Guid? Session { get; init; }

    /// <summary>A version to run; only a builder may name one.</summary>
    public int? Version { get; init; }

    /// <summary>Live, test or evaluation.</summary>
    public RunMode Mode { get; init; } = RunMode.Live;

    /// <summary>What started it.</summary>
    public RunTrigger Trigger { get; init; } = RunTrigger.Api;

    /// <summary>Tools with an effect replaced by their declared results.</summary>
    public bool DryRun { get; init; }

    /// <summary>A run nobody follows: a schedule, a webhook that does not wait, a channel.</summary>
    public bool Detached { get; init; }

    /// <summary>The caller's key for a repeated request: a seen key returns the run it started.</summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>A run with no session (L07, section 9): none is created, the input's history is the conversation, and no transcript is written.
    /// Ignored when <see cref="Session"/> names one.</summary>
    public bool Stateless { get; init; }
}

/// <summary>A started run: its identifier, its session and its component; a repeated request is marked.</summary>
public sealed record StartedRun(RunId Run, Guid? Session, RunComponent Component)
{
    /// <summary>Whether the request repeated an earlier one with the same key.</summary>
    public bool Duplicate { get; init; }

    /// <summary>The principal the run carries.</summary>
    public Principal Principal { get; init; } = null!;
}

/// <summary>A builder's test run of a design from the canvas (T6.6): the design, the entry of its test publication, and the message.</summary>
/// <param name="Principal">The builder, as themselves.</param>
/// <param name="Design">The design.</param>
/// <param name="Entry">The test publication's entry.</param>
/// <param name="Text">The message.</param>
public sealed record DesignTestRun(Principal Principal, Guid Design, ArtefactRef Entry, string Text)
{
    /// <summary>Test from the canvas, or the run of an evaluation's case (T11.5).</summary>
    public RunMode Mode { get; init; } = RunMode.Test;

    /// <summary>The editor, or an evaluation.</summary>
    public RunTrigger Trigger { get; init; } = RunTrigger.Editor;

    /// <summary>The conversation before the message, oldest first.</summary>
    public IReadOnlyList<EvaluationTurn> History { get; init; } = [];

    /// <summary>The design's version the entry is of; null for a draft's test publication.</summary>
    public Guid? DesignVersion { get; init; }

    /// <summary>The version's number.</summary>
    public int? Version { get; init; }

    /// <summary>A key that, seen before for the design, returns the run it started instead of starting another.</summary>
    public string? IdempotencyKey { get; init; }
}

/// <summary>Starts runs of apps (L07, section 1).</summary>
public interface IAppRunner
{
    /// <summary>Starts a run, or refuses with Studio's error.</summary>
    Task<Result<StartedRun>> StartAsync(AppRunRequest request, CancellationToken ct);
}

/// <summary>Whether a workspace is active.</summary>
public interface IWorkspaceStates
{
    /// <summary>True when the workspace exists and is active.</summary>
    ValueTask<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken ct);
}

/// <summary>The app runner (T3.2, T7.6; L07, sections 1, 2 and 8): load, authorise, admit, choose the entry, take the session, write the link and the
/// user's message, start through the agent plane for an agent or the run plane for a flow, and on a failed start mark the link and release the
/// session. A flow's instance has the run's identifier as its idempotency key and the run's input as its context: the text, the form's fields, the
/// session's conversation variables and its recent turns, and who asked.</summary>
public sealed class AppRunner(IAppStore apps, ISessionStore sessions, IRunLinkStore links, IRunIdempotency idempotency, IWorkspaceStates workspaces,
    IAgentPlane agents, TimeProvider time, Following.IRunFollowing? following = null, Infrastructure.Limits.IRateLimiter? limiter = null,
    IPermissionService? permissions = null, Design.IDesignVersions? versions = null, IRunPlane? runs = null, IAttachmentStore? attachments = null) : IAppRunner
{
    /// <summary>The status of a link whose run did not start.</summary>
    public const string FailedToStart = "failed_to_start";

    /// <summary>What an app runs: its live design version's entry, recorded in the run's link; or, for an app published by the development command
    /// (T3.1, kept for tests), the entry in its settings. A builder may name another version of the app's design (T9.3).</summary>
    private async Task<(Result<AppEntry> Entry, Guid? Version)> EntryAsync(App app, int? named, CancellationToken ct)
    {
        if (named is { } number && number != app.LiveVersion)
        {
            if (app.Disabled)
            {
                return (StudioErrors.Create(StudioErrors.AppDisabled, $"The app '{app.Slug}' is disabled."), null);
            }

            return versions is not null && await versions.EntryAsync(app.Workspace, app.DesignId, number, ct) is { } other
                ? (new AppEntry(other.Entry.Kind, other.Entry.Name, other.Entry.Version), other.VersionId)
                : (StudioErrors.Create(StudioErrors.AppVersionUnknown, $"The app '{app.Slug}' has no version {number} to run."), null);
        }

        var settings = app.Entry();
        if (settings.IsSuccess || app.Disabled || app.LiveVersion is not { } live || versions is null)
        {
            return (settings, null);
        }

        return await versions.EntryAsync(app.Workspace, app.DesignId, live, ct) is { } version
            ? (new AppEntry(version.Entry.Kind, version.Entry.Name, version.Entry.Version), version.VersionId)
            : (settings, null);
    }

    /// <inheritdoc />
    public async Task<Result<StartedRun>> StartAsync(AppRunRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        // studio.app.run (L11, section 5): the run in the component is its child, since the span is the ambient activity when the agent plane
        // starts the run in process.
        var measure = new RunMeasure(time.GetTimestamp());
        using var span = StudioTelemetry.Start(StudioTelemetry.Apps, "studio.app.run");
        span?.SetTag(StudioTelemetry.TenantAttribute, request.Caller.Principal.Workspace.Value);
        span?.SetTag("prism.studio.trigger", AppKinds.Name(request.Trigger));
        span?.SetTag("prism.studio.mode", AppKinds.Name(request.Mode));
        var result = await StartCoreAsync(request, measure, span, ct);
        var outcome = result.IsSuccess ? StudioInstruments.Ok : result.Error!.Code;
        if (result.IsFailure)
        {
            span.Fail(outcome);
        }

        StudioInstruments.AppRequests.Add(1, new(StudioInstruments.AppKindAttribute, measure.Kind ?? "unknown"), new(StudioInstruments.OutcomeAttribute, outcome));
        return result;
    }

    private sealed class RunMeasure(long began)
    {
        public long Began { get; } = began;

        public string? Kind { get; set; }
    }

    private async Task<Result<StartedRun>> StartCoreAsync(AppRunRequest request, RunMeasure measure, Activity? span, CancellationToken ct)
    {
        var workspace = request.Caller.Principal.Workspace;

        // 1. Load.
        var app = request.App.Id is { } id ? await apps.GetAsync(workspace, id, ct) : await apps.FindBySlugAsync(workspace, request.App.Slug ?? string.Empty, ct);
        if (app is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such app.");
        }

        if (!await workspaces.IsActiveAsync(workspace, ct))
        {
            return StudioErrors.Create(StudioErrors.WorkspaceNotActive, $"The workspace '{workspace.Value}' is not active.");
        }

        measure.Kind = AppKinds.Name(app.Kind);
        if (AppKinds.Reserved(app.Kind))
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, $"The app '{app.Slug}' is of the kind {measure.Kind}, which version 1.0 does not build.");
        }

        // 4, in part: only a builder names a version. The live version is read here, once: the link records it, so that a run in progress
        // finishes on the version it started with whatever is made live meanwhile (T9.3).
        if (request.Version is not null && request.Caller.Kind != CallerKind.Builder)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder may run a version other than the live one.");
        }

        var (entry, designVersion) = await EntryAsync(app, request.Version, ct);
        if (entry.IsFailure)
        {
            return entry.Error!;
        }

        // The version the run is on, when it is one of the design's: an app of the development command runs its own entry and no version,
        // whatever its live version says.
        var number = designVersion is null ? null : request.Version ?? app.LiveVersion;

        // 2. Authorise.
        var principal = await AuthoriseAsync(request.Caller, app, permissions, ct);
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        // 3. Admit: the app's limit, and one caller's of the app, across the instances (L08, section 6; T4.8).
        if (limiter is not null)
        {
            var whole = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.App, app.Id.ToString("N"), ct);
            if (!whole.Admitted)
            {
                return whole.ToError("of the app");
            }

            var one = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.AppCaller, CallerLimitKey(app.Id, request.Caller), ct);
            if (!one.Admitted)
            {
                return one.ToError("of the app by one caller");
            }
        }

        var component = entry.Value.Kind == ArtefactKind.Workflow ? RunComponent.Workflow : RunComponent.Agents;
        if (component == RunComponent.Workflow && runs is null)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host does not run flows.");
        }

        // 3. Admit: a seen key returns the run it started.
        var run = RunId.New(time);
        if (request.IdempotencyKey is { } key)
        {
            var claim = await idempotency.ClaimAsync(workspace, $"apps.run:{app.Id}", key, Hash(request), run, ct);
            if (claim.Existing is { } existing)
            {
                return claim.SameRequest
                    ? new StartedRun(existing.Run, existing.Session, component) { Duplicate = true, Principal = principal.Value }
                    : new Error("studio.idempotency.mismatch", "The idempotency key was used for a different request.", ErrorKind.Conflict);
            }
        }

        // 5. The session: continued, or made for this conversation; for a run with no session, one that is never stored (T9.5).
        Session session;
        Session? created = null;
        var stateless = request.Stateless && request.Session is null;
        if (request.Session is { } sessionId)
        {
            var found = await sessions.GetAsync(workspace, sessionId, ct);
            if (found is null || found.App != app.Id || found.Party != PartyOf(request.Caller, principal.Value))
            {
                await ForgetAsync(request, app, ct);
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such session.");
            }

            session = found;
        }
        else
        {
            // A new session is added in the link's transaction.
            session = new Session(Guid.CreateVersion7(time.GetUtcNow()), workspace, app.Id, PartyOf(request.Caller, principal.Value)) { CreatedAt = time.GetUtcNow() };
            created = stateless ? null : session;
        }

        // 5a. The turn's attachments (T9.1): bound to this session, so that no other session can hand them to a run.
        IReadOnlyList<ChatAttachment> files = [];
        if (request.Input.Attachments.Count > 0)
        {
            var bound = attachments is null ? null : await attachments.BindAsync(workspace, app.Id, session.Party, session.Id, request.Input.Attachments, ct);
            if (bound is null)
            {
                await ForgetAsync(request, app, ct);
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such attachment.");
            }

            files = bound;
        }

        // 6. The link and the user's message, with the session taken, in one transaction.
        var link = new RunLink(run, workspace, component, run.Value)
        {
            App = app.Id,
            Design = app.DesignId,
            DesignVersion = designVersion,
            Version = number,
            Artefact = new ArtefactRef(entry.Value.Kind, entry.Value.Name, entry.Value.Version),
            Session = stateless ? null : session.Id,
            Mode = request.Mode,
            Trigger = request.Trigger,
            StartedByKind = principal.Value.Kind.ToString().ToLowerInvariant(),
            StartedBy = principal.Value.Subject,
            StartedAt = time.GetUtcNow(),
        };
        var userMessage = new Message(Guid.CreateVersion7(time.GetUtcNow()), session.Id, "user", request.Input.Text) { Attachments = [.. files.Select(f => f.AsMessage())] };
        if (!await links.BeginAsync(link, stateless ? null : userMessage, created, ct))
        {
            await ForgetAsync(request, app, ct);
            return StudioErrors.Create(StudioErrors.SessionBusy, "The session is busy with another run.");
        }

        // 7. Start in the component, as the principal, with Studio's run identifier. Studio's own time ends here (STU-PERF-4).
        span?.SetTag(StudioTelemetry.RunAttribute, run.Value);
        span?.SetTag(StudioTelemetry.SessionAttribute, session.Id.ToString());
        span?.SetTag(StudioTelemetry.AppAttribute, app.Id.ToString());
        span?.SetTag(StudioTelemetry.DesignAttribute, app.DesignId.ToString());
        span?.SetTag(StudioTelemetry.VersionAttribute, number ?? 0);
        StudioInstruments.AppOverhead.Record(time.GetElapsedTime(measure.Began).TotalSeconds, new KeyValuePair<string, object?>(StudioInstruments.AppKindAttribute, measure.Kind));
        if (component == RunComponent.Workflow)
        {
            return await StartFlowAsync(request, app, entry.Value, run, session, principal.Value, files, ct, stateless);
        }

        var componentSession = session.ComponentSession ?? ("ses_" + Guid.CreateVersion7(time.GetUtcNow()).ToString("N"));
        AgentRunStarted started;
        try
        {
            started = await agents.StartRunAsync(principal.Value, new AgentRunStart(entry.Value.Name, entry.Value.Version, run)
            {
                Input = [.. request.Input.History.Select(t => new ChatMessage(t.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, t.Text)),
                    await UserInputAsync(workspace, request.Input.Text, files, ct)],
                Session = componentSession,
                IdempotencyKey = run.Value,
                User = principal.Value.Kind == PrincipalKind.User ? principal.Value.Subject : null,
                Detached = request.Detached,
                DryRun = request.DryRun,
                Metadata = new Dictionary<string, string>
                {
                    ["prism.studio.app"] = app.Id.ToString(),
                    ["prism.studio.design"] = app.DesignId.ToString(),
                    ["prism.studio.version"] = (number ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["prism.studio.mode"] = AppKinds.Name(request.Mode),
                    ["prism.studio.trigger"] = AppKinds.Name(request.Trigger),
                },
            }, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(workspace, run, FailedToStart, time.GetUtcNow(), null, ct);
            await sessions.ReleaseAsync(workspace, session.Id, run, ct);
            await ForgetAsync(request, app, ct);
            return failure.Error;
        }

        if (session.ComponentSession is null && !stateless)
        {
            await sessions.SetComponentSessionAsync(workspace, session.Id, started.Session, ct);
        }

        // Every run an app starts has one follower, which writes its turn whether or not anyone is connected (L07, section 5).
        if (following is not null)
        {
            await following.EnqueueAsync(new Following.FollowedRun(workspace, run, app.Id, stateless ? null : session.Id), ct);
        }

        return new StartedRun(run, stateless ? null : session.Id, RunComponent.Agents) { Principal = principal.Value };
    }

    // A flow's run (T7.6): an instance of the flow's artefact with the run's identifier as its key and the run's input as its context; the link
    // records the instance, and the follower writes the turn.
    private async Task<Result<StartedRun>> StartFlowAsync(AppRunRequest request, App app, AppEntry entry, RunId run, Session session, Principal principal,
        IReadOnlyList<ChatAttachment> files, CancellationToken ct, bool stateless = false)
    {
        var workspace = app.Workspace;
        FlowRunStarted started;
        try
        {
            started = await runs!.StartAsync(principal, new FlowRunStart(entry.Name, entry.Version, run)
            {
                Context = await FlowContextAsync(request, session, principal, ct, run, files, stateless),
                CorrelationId = session.Id.ToString(),
                Initiator = principal.Subject,
            }, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(workspace, run, FailedToStart, time.GetUtcNow(), null, ct);
            await sessions.ReleaseAsync(workspace, session.Id, run, ct);
            await ForgetAsync(request, app, ct);
            return failure.Error;
        }

        await links.SetComponentRefAsync(workspace, run, started.InstanceId, ct);
        if (following is not null)
        {
            await following.EnqueueAsync(new Following.FollowedRun(workspace, run, app.Id, stateless ? null : session.Id), ct);
        }

        return new StartedRun(run, stateless ? null : session.Id, RunComponent.Workflow) { Principal = principal };
    }

    /// <summary>The input of a flow's run (L07, section 1; the shape the node pack's Begin reads): the text, the form's fields, the session's
    /// conversation variables and its recent turns, and who asked.</summary>
    public async ValueTask<JsonElement> FlowContextAsync(AppRunRequest request, Session session, Principal principal, CancellationToken ct, RunId? run = null,
        IReadOnlyList<ChatAttachment>? files = null, bool stateless = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(principal);
        // The earlier turns: the session's messages of runs other than this one, which has written its user's message already; with no session,
        // the input's history.
        var history = stateless
            ? request.Input.History.TakeLast(20).Select(t => new { role = t.Role, content = t.Text }).ToList()
            : (await sessions.ReadMessagesAsync(session.Workspace, session.Id, ct)).Where(m => m.Role is "user" or "assistant" && m.Run != null && m.Run != run).TakeLast(20)
                .Select(m => new { role = m.Role, content = m.Text }).ToList();
        return JsonSerializer.SerializeToElement(new
        {
            query = request.Input.Text,
            inputs = request.Input.Fields,
            history,
            conversationTurns = history.Count(m => m.role == "user"),
            variables = session.Variables,
            userId = principal.Kind == PrincipalKind.User ? principal.Subject : null,
            session = stateless ? (Guid?)null : session.Id,
            files = (files ?? []).Select(f => new { id = f.Id, name = f.Name, mediaType = f.MediaType, sizeBytes = f.SizeBytes, blob = f.Hash }).ToList(),

            // A dry run (T11.1): the nodes with an effect give their declared result and execute nothing.
            dryRun = request.DryRun,
        }, ContextJson);
    }

    // The user's message to an agent (T9.1): the text, and each attached file's bytes with its media type and name.
    private async ValueTask<ChatMessage> UserInputAsync(WorkspaceId workspace, string text, IReadOnlyList<ChatAttachment> files, CancellationToken ct)
    {
        var message = new ChatMessage(ChatRole.User, text);
        foreach (var file in files)
        {
            if (await attachments!.ReadAsync(workspace, file.Hash, ct) is { } bytes)
            {
                message.Contents.Add(new DataContent(bytes, file.MediaType) { Name = file.Name });
            }
        }

        return message;
    }

    private static readonly JsonSerializerOptions ContextJson = new(JsonSerializerDefaults.Web);

    /// <summary>A test run from the canvas (T6.6; L07, section 8): a builder runs a design's test publication as themselves, with the mode
    /// <c>test</c> and the trigger <c>editor</c>, which the link, the run's metadata and the component's record carry. No app and no session.</summary>
    public async Task<Result<StartedRun>> StartTestAsync(DesignTestRun request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var workspace = request.Principal.Workspace;
        if (!await workspaces.IsActiveAsync(workspace, ct))
        {
            return StudioErrors.Create(StudioErrors.WorkspaceNotActive, $"The workspace '{workspace.Value}' is not active.");
        }

        var run = RunId.New(time);
        var component = request.Entry.Kind == ArtefactKind.Workflow ? RunComponent.Workflow : RunComponent.Agents;
        if (request.IdempotencyKey is { } key)
        {
            var claim = await idempotency.ClaimAsync(workspace, $"design.run:{request.Design:N}", key, key, run, ct);
            if (claim.Existing is { } existing)
            {
                return new StartedRun(existing.Run, null, component) { Duplicate = true, Principal = request.Principal };
            }
        }

        if (component == RunComponent.Workflow)
        {
            return await StartFlowTestAsync(request, run, ct);
        }

        var link = new RunLink(run, workspace, RunComponent.Agents, run.Value)
        {
            Design = request.Design,
            DesignVersion = request.DesignVersion,
            Version = request.Version,
            Artefact = request.Entry,
            Mode = request.Mode,
            Trigger = request.Trigger,
            StartedByKind = request.Principal.Kind.ToString().ToLowerInvariant(),
            StartedBy = request.Principal.Subject,
            StartedAt = time.GetUtcNow(),
        };
        await links.BeginAsync(link, null, null, ct);
        try
        {
            var metadata = new Dictionary<string, string>
            {
                ["prism.studio.design"] = request.Design.ToString(),
                ["prism.studio.mode"] = AppKinds.Name(request.Mode),
                ["prism.studio.trigger"] = AppKinds.Name(request.Trigger),
            };
            if (request.Version is { } number)
            {
                metadata["prism.studio.version"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            await agents.StartRunAsync(request.Principal, new AgentRunStart(request.Entry.Name, request.Entry.Version, run)
            {
                Input = [.. request.History.Select(t => new ChatMessage(t.Role switch { "assistant" => ChatRole.Assistant, "system" => ChatRole.System, _ => ChatRole.User }, t.Text)),
                    new ChatMessage(ChatRole.User, request.Text)],
                Session = "ses_" + Guid.CreateVersion7(time.GetUtcNow()).ToString("N"),
                IdempotencyKey = run.Value,
                User = request.Principal.Kind == PrincipalKind.User ? request.Principal.Subject : null,
                Detached = request.Mode == RunMode.Evaluation,
                Metadata = metadata,
            }, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(workspace, run, FailedToStart, time.GetUtcNow(), null, ct);
            return failure.Error;
        }

        return new StartedRun(run, null, RunComponent.Agents) { Principal = request.Principal };
    }

    // A test run of a flow (T7.6): an instance of the test publication's flow, with the message as its query, recorded in a link of its own.
    private async Task<Result<StartedRun>> StartFlowTestAsync(DesignTestRun request, RunId run, CancellationToken ct)
    {
        if (runs is null)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host does not run flows.");
        }

        var workspace = request.Principal.Workspace;
        var link = new RunLink(run, workspace, RunComponent.Workflow, run.Value)
        {
            Design = request.Design,
            DesignVersion = request.DesignVersion,
            Version = request.Version,
            Artefact = request.Entry,
            Mode = request.Mode,
            Trigger = request.Trigger,
            StartedByKind = request.Principal.Kind.ToString().ToLowerInvariant(),
            StartedBy = request.Principal.Subject,
            StartedAt = time.GetUtcNow(),
        };
        await links.BeginAsync(link, null, null, ct);
        try
        {
            var started = await runs.StartAsync(request.Principal, new FlowRunStart(request.Entry.Name, request.Entry.Version, run)
            {
                Context = request.History.Count == 0
                    ? JsonSerializer.SerializeToElement(new { query = request.Text, userId = request.Principal.Kind == PrincipalKind.User ? request.Principal.Subject : null }, ContextJson)
                    : JsonSerializer.SerializeToElement(new
                    {
                        query = request.Text,
                        history = request.History.Select(t => new { role = t.Role, content = t.Text }).ToList(),
                        conversationTurns = request.History.Count(t => t.Role == "user"),
                        userId = request.Principal.Kind == PrincipalKind.User ? request.Principal.Subject : null,
                    }, ContextJson),
                Initiator = request.Principal.Subject,
            }, ct);
            await links.SetComponentRefAsync(workspace, run, started.InstanceId, ct);
        }
        catch (PlaneException failure)
        {
            await links.FinishAsync(workspace, run, FailedToStart, time.GetUtcNow(), null, ct);
            return failure.Error;
        }

        return new StartedRun(run, null, RunComponent.Workflow) { Principal = request.Principal };
    }

    private async ValueTask ForgetAsync(AppRunRequest request, App app, CancellationToken ct)
    {
        if (request.IdempotencyKey is { } key)
        {
            await idempotency.ForgetAsync(request.Caller.Principal.Workspace, $"apps.run:{app.Id}", key, ct);
        }
    }

    /// <summary>Who the run carries (L07, section 8): a member as themselves where the app's access allows them; a key, a schedule, a webhook and an
    /// event as the app's principal; a builder as themselves.</summary>
    public static Result<Principal> Authorise(Caller caller, App app)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(app);
        switch (caller.Kind)
        {
            case CallerKind.Member when app.Access == AppAccess.Members:
            case CallerKind.Builder:
                return caller.Principal;
            case CallerKind.Member:
                return StudioErrors.Create(StudioErrors.AuthForbidden, $"The app '{app.Slug}' is not open to every member.");
            case CallerKind.ApiKey when app.Access == AppAccess.Key || caller.KeyScope.Contains(app.Id):
            case CallerKind.Embed when app.Access == AppAccess.Link && caller.KeyScope.Contains(app.Id):
            case CallerKind.Trigger when caller.Principal.Workspace == app.Workspace:
                return AppPrincipal(app);
            case CallerKind.Channel when app.Kind == AppKind.Channel:
                // L07, sections 8 and 10: a visitor runs as the app; a member of a linked directory as themselves.
                return caller.Principal.Kind == PrincipalKind.User ? caller.Principal : AppPrincipal(app);
            default:
                return StudioErrors.Create(StudioErrors.AuthForbidden, $"The app '{app.Slug}' cannot be used with this key.");
        }
    }

    /// <summary>Who runs as whom (L07, section 8), with membership and grants (L08, section 3.1): a member uses an app open to members, and one
    /// open to named people when they own it, hold a grant on it or its solution, or edit anyone's; without a permission service, only the former.</summary>
    public static async ValueTask<Result<Principal>> AuthoriseAsync(Caller caller, App app, IPermissionService? permissions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(app);
        if (caller.Kind == CallerKind.Member && app.Access == AppAccess.Named && permissions is not null)
        {
            return await permissions.CheckAsync(caller.Principal, Permission.UseApps, AppResources.Of(app), ct)
                ? caller.Principal
                : StudioErrors.Create(StudioErrors.AuthForbidden, $"The app '{app.Slug}' is open to named people and groups, and the caller is not one of them.");
        }

        return Authorise(caller, app);
    }

    /// <summary>Admits one request of an app by a caller (L08, section 6), as a run's start is admitted: the app's limit, then the caller's of
    /// the app, across the instances. For a turn that starts no run, the answer to a waiting run's question, which the runner does not see.
    /// Null when it is admitted, or without a limiter.</summary>
    public static async ValueTask<Error?> AdmitAsync(Infrastructure.Limits.IRateLimiter? limiter, Guid app, Caller caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (limiter is null)
        {
            return null;
        }

        var whole = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.App, app.ToString("N"), ct);
        if (!whole.Admitted)
        {
            return whole.ToError("of the app");
        }

        var one = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.AppCaller, CallerLimitKey(app, caller), ct);
        return one.Admitted ? null : one.ToError("of the app by one caller");
    }

    /// <summary>The key of one caller's limit of an app (L08, section 6: <c>app:&lt;id&gt;:&lt;visitor or user or key&gt;</c>): a visitor's own, so
    /// that the visitors of one embed token do not share it (T9.2); otherwise the caller's subject.</summary>
    public static string CallerLimitKey(Guid app, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return caller.Visitor is { Length: > 0 } visitor ? $"{app:N}:visitor:{visitor}" : $"{app:N}:{caller.Principal.Subject}";
    }

    /// <summary>An app's own principal: <c>app:&lt;id&gt;</c>, with the least that running needs.</summary>
    public static Principal AppPrincipal(App app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return new Principal(app.Workspace, $"app:{app.Id}", PrincipalKind.App).WithPermissions(PermissionMap.Components.SelectMany(PermissionMap.ForApp));
    }

    /// <summary>Whose a session is (L07, sections 2 and 8): a member's own; a visitor's while they hold their identifier; otherwise the principal's,
    /// such as a key's.</summary>
    public static SessionParty PartyOf(Caller caller, Principal principal)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(principal);
        if (caller.Visitor is { Length: > 0 } visitor)
        {
            return new SessionParty.Visitor("visitor:" + visitor);
        }

        return principal.Kind == PrincipalKind.User && Guid.TryParse(principal.Subject.StartsWith("user:", StringComparison.Ordinal) ? principal.Subject[5..] : principal.Subject, out var user)
            ? new SessionParty.User(user)
            : new SessionParty.Visitor(principal.Subject);
    }

    private static string Hash(AppRunRequest request) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{request.Input.Text}\n{request.Input.Fields.GetRawText()}\n{request.Session}\n{request.Version}\n{request.Mode}{(request.Input.Attachments.Count == 0 ? string.Empty : "\n" + string.Join(',', request.Input.Attachments))}")));
}

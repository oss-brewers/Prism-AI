using System.Globalization;
using System.Text.Json;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Following;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Server.Runs;

/// <summary>The handlers of the run routes (L09, sections 3.2 and 3.3; L07, section 5): each resolves the run's link and app in the request's
/// workspace, authorises the caller for the app as the runner does, and acts as the principal that the run carries.</summary>
public sealed class RunRoutes(IWorkspaceContext workspace, IAppRunner runner, IAppStore apps, IRunLinkStore links, RunComponents agents, RunStreams streams,
    StreamLimits limits, LeaveCanceller leaving, IHostApplicationLifetime lifetime, TimeProvider time, IPermissionService permissions, IRunList? list = null)
{
    /// <summary>The longest wait a start may ask for.</summary>
    public static readonly TimeSpan MaximumWait = TimeSpan.FromMinutes(2);

    /// <summary>How often a waiting start asks for the run's state.</summary>
    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);

    private static readonly string[] Terminal = ["completed", "failed", "cancelled", "expired"];

    /// <summary><c>POST …/apps/{app}/runs</c>: starts a run; answers with its stream, with the finished run within <c>wait</c>, or <c>202</c>.</summary>
    public async Task<IResult> StartAsync(HttpContext http, string app, StartRunBody? body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (body?.Input?.Text is not { Length: > 0 } text)
        {
            return Invalid("input.text", "The run needs input.text.");
        }

        if (body.Input.Fields is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Undefined and not JsonValueKind.Null })
        {
            return Invalid("input.fields", "input.fields is an object.");
        }

        TimeSpan? wait = null;
        if (body.Wait is { Length: > 0 } duration)
        {
            if (!TryDuration(duration, out var parsed) || parsed < TimeSpan.Zero || parsed > MaximumWait)
            {
                return Invalid("wait", "wait is an ISO 8601 duration of at most PT2M.");
            }

            wait = parsed;
        }

        var caller = CallerOf();
        var request = new AppRunRequest(Guid.TryParse(app, out var id) ? AppRef.ById(id) : AppRef.BySlug(app), caller,
            new AppInput(text) { Fields = body.Input.Fields is { ValueKind: JsonValueKind.Object } fields ? fields.Clone() : Plans.PlanJson.EmptyObject })
        {
            Session = body.Session,
            DryRun = body.DryRun,
            IdempotencyKey = http.Request.Headers["Idempotency-Key"].ToString() is { Length: > 0 } key ? key : null,
        };
        if (request.IdempotencyKey is { Length: > 200 })
        {
            return Invalid("Idempotency-Key", "An Idempotency-Key is at most 200 characters.");
        }

        var started = await runner.StartAsync(request, ct);
        if (started.IsFailure)
        {
            return started.Error!.ToProblem();
        }

        var run = started.Value;
        var link = await links.GetAsync(caller.Principal.Workspace, run.Run, ct);
        var found = link?.App is { } appId ? await apps.GetAsync(caller.Principal.Workspace, appId, ct) : null;
        if (link is null || found is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The run's record was not found.").ToProblem();
        }

        if (body.Stream || http.Request.Headers.Accept.ToString().Contains(SseWriter.ContentType, StringComparison.OrdinalIgnoreCase))
        {
            return await StreamAsync(http, found, run.Principal, run.Run, null, ct);
        }

        var info = await agents.GetRunAsync(run.Principal, run.Run, ct);
        if (wait is { } limit)
        {
            var deadline = time.GetUtcNow() + limit;
            while (!IsTerminal(info) && time.GetUtcNow() < deadline)
            {
                await Task.Delay(Poll, time, ct);
                info = await agents.GetRunAsync(run.Principal, run.Run, ct);
            }
        }

        var view = View(link, found, info, null, http);
        if (IsTerminal(info) && wait is not null)
        {
            return Results.Ok(new RunResult(view) { Events = view.Links.Events, Output = new RunOutputView { Text = info!.Output, Structured = info.StructuredOutput } });
        }

        return Results.Accepted(RunPath(http, run.Run), new RunResult(view) { Events = view.Links.Events });
    }

    /// <summary><c>GET /runs/{run}</c>.</summary>
    public async Task<IResult> GetAsync(HttpContext http, string run, CancellationToken ct)
    {
        var resolved = await ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!.ToProblem();
        }

        var (link, app, principal) = resolved.Value;
        var info = await agents.GetRunAsync(principal, link.Run, ct);
        var item = list is null ? null : await list.GetAsync(principal.Workspace, link.Run, ct);
        var sources = IsTerminal(info) ? await agents.GetSourcesAsync(principal, link.Run, ct) : [];
        return Results.Ok(View(link, app, info, info?.Pending, http, item) with
        {
            Sources = sources.Count == 0 ? null : [.. sources.Select(s => new RunSourceView(s.Number, s.Document)
            {
                DocumentName = s.DocumentName, Dataset = s.Dataset, Chunk = s.Chunk, Pages = s.Pages, Score = s.Score, Step = s.Step, Origin = s.Origin,
            })],
        });
    }

    /// <summary><c>GET /runs/{run}/events</c>, resumed after <c>Last-Event-ID</c>.</summary>
    public async Task<IResult> EventsAsync(HttpContext http, string run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        var resolved = await ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!.ToProblem();
        }

        var (link, app, principal) = resolved.Value;
        var last = http.Request.Headers["Last-Event-ID"].ToString() is { Length: > 0 } header ? header : http.Request.Query["lastEventId"].ToString() is { Length: > 0 } q ? q : null;
        return await StreamAsync(http, app, principal, link.Run, last, ct);
    }

    /// <summary><c>POST /runs/{run}/cancel</c>, <c>/suspend</c>, <c>/resume</c>.</summary>
    public async Task<IResult> ControlAsync(HttpContext http, string run, string action, ControlBody? body, CancellationToken ct)
    {
        var resolved = await ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!.ToProblem();
        }

        var (link, app, principal) = resolved.Value;
        var permission = action == "cancel" ? "runs.cancel" : "runs.suspend";
        if (!principal.Permissions.Contains(permission) && !(action == "cancel" && link.StartedBy == principal.Subject))
        {
            return Forbidden(permission);
        }

        // The starter may stop their own run: the component is asked as the app, which may.
        // A test run (no app) was started as its builder, who stops it as themselves.
        var actor = principal.Permissions.Contains(permission) ? principal
            : app is null ? principal.WithPermissions([.. principal.Permissions, permission])
            : AppRunner.AppPrincipal(app).WithPermissions([permission]);
        switch (action)
        {
            case "cancel":
                await agents.CancelAsync(actor, link.Run, body?.Reason, ct);
                break;
            case "suspend":
                await agents.SuspendAsync(actor, link.Run, body?.Reason, ct);
                break;
            default:
                await agents.ResumeAsync(actor, link.Run, body?.Reason, ct);
                break;
        }

        var info = await agents.GetRunAsync(principal, link.Run, ct);
        return Results.Ok(View(link, app, info, info?.Pending, http));
    }

    /// <summary><c>POST /runs/{run}/inputs/{requestId}</c>: answers the run's question.</summary>
    public async Task<IResult> AnswerAsync(HttpContext http, string run, string requestId, AnswerBody? body, CancellationToken ct)
    {
        var resolved = await ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!.ToProblem();
        }

        if (body is null || body.Values.ValueKind == JsonValueKind.Undefined)
        {
            return Invalid("values", "The answer needs values.");
        }

        var (link, app, principal) = resolved.Value;
        if (!principal.Permissions.Contains("runs.answer"))
        {
            return Forbidden("runs.answer");
        }

        // A route value keeps an encoded slash encoded.
        var request = Uri.UnescapeDataString(requestId);
        if ((await agents.GetPendingAsync(principal, link.Run, ct)).All(p => p.Id != request || p.Kind != PendingKind.Question))
        {
            return StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The question was answered already, or the run does not ask it.").ToProblem();
        }

        await agents.AnswerAsync(principal, link.Run, request, body.Values.Clone(), ct);
        var info = await agents.GetRunAsync(principal, link.Run, ct);
        return Results.Ok(View(link, app, info, info?.Pending, http));
    }

    internal Caller CallerOf()
    {
        var principal = workspace.RequirePrincipal();
        return workspace.IsKey ? new Caller(CallerKind.ApiKey, principal) { KeyScope = workspace.KeyApps }
            : workspace.IsEmbed ? new Caller(CallerKind.Embed, principal) { KeyScope = workspace.KeyApps }
            : new Caller(CallerKind.Member, principal);
    }

    internal async Task<Result<(RunLink Link, App? App, Principal Principal)>> ResolveAsync(string run, CancellationToken ct)
    {
        var caller = CallerOf();
        var notFound = StudioErrors.Create(StudioErrors.NotFound, "There is no such run.");
        if (string.IsNullOrWhiteSpace(run) || run.Length > 128)
        {
            return notFound;
        }

        var link = await links.GetAsync(caller.Principal.Workspace, new RunId(run), ct);
        if (link is { App: null } test)
        {
            // A test run from the canvas has no app: the builder who started it reads it (T6.6).
            return caller.Kind == CallerKind.Member && test.StartedBy == caller.Principal.Subject ? (test, null, caller.Principal) : notFound;
        }

        var app = link?.App is { } id ? await apps.GetAsync(caller.Principal.Workspace, id, ct) : null;
        if (link is null || app is null)
        {
            return notFound;
        }

        // A member reads a run as themselves, whatever the app's access, which says who may use it: the runs they started, and those of the apps
        // on which they hold ReadRuns: their own, or every app for an administrator (L08, section 3.3). A key reads, as the app, the runs of the
        // apps it may use.
        if (caller.Kind == CallerKind.Member)
        {
            return link.StartedBy == caller.Principal.Subject || await permissions.CheckAsync(caller.Principal, Permission.ReadRuns, AppResources.Of(app), ct)
                ? (link, app, caller.Principal)
                : notFound;
        }

        var principal = AppRunner.Authorise(caller, app);
        return principal.IsFailure ? notFound : (link, app, principal.Value);
    }

    /// <summary>The event stream of a test run that was just started from the canvas (T6.6), which has no app.</summary>
    public Task<IResult> StreamTestAsync(HttpContext http, Principal principal, RunId run, CancellationToken ct) => StreamAsync(http, null, principal, run, null, ct);

    private async Task<IResult> StreamAsync(HttpContext http, App? app, Principal principal, RunId run, string? lastEventId, CancellationToken ct)
    {
        using var place = limits.TryEnter(workspace.RequirePrincipal().Subject, out var refusal);
        if (place is null)
        {
            return refusal!.ToProblem();
        }

        var attachment = app is null ? null : await leaving.AttachAsync(app, run, ct);
        try
        {
            await SseWriter.StreamAsync(http.Response, streams.Open(principal, run, lastEventId, ct), time, lifetime.ApplicationStopping, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The client left.
        }
        finally
        {
            if (attachment is not null)
            {
                await attachment.DisposeAsync();
            }
        }

        return Results.Empty;
    }

    private static bool IsTerminal(AgentRunInfo? info) => info is not null && Terminal.Contains(StatusOf(info.Status));

    /// <summary>A component's status as the wire names it.</summary>
    public static string StatusOf(string status) => status switch
    {
        "WaitingForInput" or "WaitingForApproval" or "Waiting" => "waiting",
        _ => status.ToLowerInvariant(),
    };

    /// <summary>A link's final status as the wire names it: a run that did not start failed.</summary>
    public static string FinalStatusOf(string status) => status == AppRunner.FailedToStart ? "failed" : status;

    /// <summary>A run as the routes answer it (L09, section 3.3): its link, its app, its state in its component where known, and, read with the link,
    /// its design and the version it ran (T11.1).</summary>
    internal static RunView View(RunLink link, App? app, AgentRunInfo? info, IReadOnlyList<PendingItem>? pending, HttpContext http, RunListItem? item = null) => new()
    {
        Id = link.Run.Value,
        Status = info is not null ? StatusOf(info.Status) : link.FinalStatus is { } final ? FinalStatusOf(final) : "queued",
        Component = AppKinds.Name(link.Component),
        App = app is null ? item?.AppSlug is { } slug && link.App is { } appId ? new AppView(appId, slug) : null : new AppView(app.Id, app.Slug),
        Design = item is null ? null : new RunDesignView(link.Design, item.DesignSlug, item.DesignKind) { Solution = item.SolutionSlug },
        Version = link.Version ?? item?.Version,
        Mode = AppKinds.Name(link.Mode),
        Trigger = AppKinds.Name(link.Trigger),
        StartedBy = new StartedByView(link.StartedByKind, link.StartedBy),
        SessionId = link.Session,
        StartedAt = link.StartedAt,
        FinishedAt = link.FinishedAt,
        WaitingFor = pending is { Count: > 0 }
            ? [.. pending.Select(p => new WaitingView(InboxIds.For(InboxIds.Agents, link.Run, p.Id), p.Kind == PendingKind.Question ? "question" : "toolApproval", p.Id))]
            : null,
        Usage = (info?.Cost ?? link.Cost) is { } cost ? new UsageView(cost.ToString(CultureInfo.InvariantCulture), "USD") : null,
        Links = new RunLinksView(RunPath(http, link.Run) + "/events")
        {
            Self = RunPath(http, link.Run),
            Trace = RunPath(http, link.Run) + "/trace",
            Canvas = item is { SolutionSlug: { } solution, DesignSlug: { } design, Version: { } number }
                ? $"/api/v1/workspaces/{http.Request.RouteValues[EndpointModuleExtensions.WorkspaceRouteValue]}/solutions/{solution}/designs/{design}/versions/{number.ToString(CultureInfo.InvariantCulture)}"
                : null,
        },
    };

    private static string RunPath(HttpContext http, RunId run) =>
        $"/api/v1/workspaces/{http.Request.RouteValues[EndpointModuleExtensions.WorkspaceRouteValue]}/runs/{Uri.EscapeDataString(run.Value)}";

    private static bool TryDuration(string text, out TimeSpan value)
    {
        try
        {
            value = XmlConvert.ToTimeSpan(text);
            return true;
        }
        catch (FormatException)
        {
            value = default;
            return false;
        }
    }

    private static IResult Invalid(string field, string message) =>
        (new Error("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] }).ToProblem();

    private static IResult Forbidden(string permission) =>
        (StudioErrors.Create(StudioErrors.AuthForbidden, $"The caller lacks the permission {permission}.") with
        {
            Details = new Dictionary<string, string> { ["permission"] = permission },
        }).ToProblem();
}

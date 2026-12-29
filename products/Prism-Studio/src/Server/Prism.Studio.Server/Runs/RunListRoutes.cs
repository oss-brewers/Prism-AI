using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Apps.Tracing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Server.Runs;

/// <summary>The query of <c>GET /runs</c> (T11.1; L09, section 3.3).</summary>
public sealed record RunListParameters
{
    /// <summary>An app, by identifier or slug.</summary>
    [FromQuery(Name = "app")]
    public string? App { get; init; }

    /// <summary>A design, by identifier or slug.</summary>
    [FromQuery(Name = "design")]
    public string? Design { get; init; }

    /// <summary>A version of the design, by number.</summary>
    [FromQuery(Name = "version")]
    public int? Version { get; init; }

    /// <summary>Who started it: a subject such as <c>user:…</c>, or <c>me</c>.</summary>
    [FromQuery(Name = "startedBy")]
    public string? StartedBy { get; init; }

    /// <summary>Statuses, separated by commas: <c>queued</c>, <c>running</c>, <c>waiting</c>, <c>suspended</c>, <c>completed</c>, <c>failed</c>,
    /// <c>cancelled</c>, <c>expired</c>.</summary>
    [FromQuery(Name = "status")]
    public string? Status { get; init; }

    /// <summary><c>live</c>, <c>test</c> or <c>evaluation</c>.</summary>
    [FromQuery(Name = "mode")]
    public string? Mode { get; init; }

    /// <summary><c>chat</c>, <c>api</c>, <c>schedule</c>, <c>webhook</c>, <c>channel</c>, <c>editor</c> or <c>evaluation</c>.</summary>
    [FromQuery(Name = "trigger")]
    public string? Trigger { get; init; }

    /// <summary>Started at or after, RFC 3339.</summary>
    [FromQuery(Name = "from")]
    public DateTimeOffset? From { get; init; }

    /// <summary>Started before, RFC 3339.</summary>
    [FromQuery(Name = "to")]
    public DateTimeOffset? To { get; init; }

    /// <summary>Cost at least, a decimal.</summary>
    [FromQuery(Name = "minCost")]
    public decimal? MinCost { get; init; }

    /// <summary>Cost at most, a decimal.</summary>
    [FromQuery(Name = "maxCost")]
    public decimal? MaxCost { get; init; }

    /// <summary>The page's cursor.</summary>
    [FromQuery(Name = "cursor")]
    public string? Cursor { get; init; }

    /// <summary>At most, from 1 to 200; 50 when left out.</summary>
    [FromQuery(Name = "limit")]
    public int? Limit { get; init; }
}

/// <summary>The body of <c>POST /runs/{run}/rerun</c>.</summary>
public sealed record RerunBody
{
    /// <summary>For a flow, take the same instance up from its last checkpoint instead of starting anew.</summary>
    public bool FromCheckpoint { get; init; }
}

/// <summary>A page of runs.</summary>
/// <param name="Items">The runs, newest first.</param>
public sealed record RunPage(IReadOnlyList<RunView> Items)
{
    /// <summary>The next page's cursor; absent on the last.</summary>
    public string? NextCursor { get; init; }
}

/// <summary>
/// The handlers of the run list, a run's trace and a rerun (T11.1; L09, section 3.3; design 09, section 2.1). The list reads <c>run_links</c> with
/// the filters on their indexes and joins each open run with the state its component reports; a run whose component no longer has it is listed
/// with what the link holds. Each run is shown to whom <see cref="RunRoutes"/> would show it: a member sees the runs they started and those of the
/// apps on which they hold <see cref="Permission.ReadRuns"/>; a key, the runs of the apps it may use.
/// </summary>
public sealed class RunListRoutes(RunRoutes runs, IRunList list, IAppStore apps, RunComponents components, RunTraces traces,
    RunReruns reruns, IPermissionService permissions)
{
    private readonly IAppStore apps = apps;
    private readonly IPermissionService permissions = permissions;

    private static readonly string[] Ended = ["completed", "failed", "cancelled", "expired"];
    private static readonly string[] Open = ["queued", "running", "waiting", "suspended"];

    /// <summary><c>GET /runs</c>.</summary>
    public async Task<IResult> ListAsync(HttpContext http, RunListParameters q, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(q);
        var caller = runs.CallerOf();
        var principal = caller.Principal;
        var limit = q.Limit ?? 50;
        if (limit is < 1 or > 200)
        {
            return Invalid("limit", "limit is from 1 to 200.");
        }

        var statuses = (q.Status ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (statuses.Any(s => !Ended.Contains(s) && !Open.Contains(s)))
        {
            return Invalid("status", "status names queued, running, waiting, suspended, completed, failed, cancelled or expired.");
        }

        if (statuses.Any(Ended.Contains) && statuses.Any(Open.Contains))
        {
            return Invalid("status", "status names runs that ended or runs that have not, not both.");
        }

        RunMode? mode = null;
        if (q.Mode is { Length: > 0 } m)
        {
            if (!TryKind<RunMode>(m, out var parsed))
            {
                return Invalid("mode", "mode is live, test or evaluation.");
            }

            mode = parsed;
        }

        RunTrigger? trigger = null;
        if (q.Trigger is { Length: > 0 } t)
        {
            if (!TryKind<RunTrigger>(t, out var parsed))
            {
                return Invalid("trigger", "trigger is chat, api, schedule, webhook, channel, editor or evaluation.");
            }

            trigger = parsed;
        }

        Guid? appId = null;
        if (q.App is { Length: > 0 } appRef)
        {
            var app = Guid.TryParse(appRef, out var id) ? await apps.GetAsync(principal.Workspace, id, ct) : await apps.FindBySlugAsync(principal.Workspace, appRef, ct);
            if (app is null)
            {
                return Results.Ok(new RunPage([]));
            }

            appId = app.Id;
        }

        var query = new RunListQuery
        {
            App = appId,
            Design = Guid.TryParse(q.Design, out var designId) ? designId : null,
            DesignSlug = q.Design is { Length: > 0 } slug && !Guid.TryParse(slug, out _) ? slug : null,
            Version = q.Version,
            StartedBy = q.StartedBy == "me" ? principal.Subject : q.StartedBy,
            Ended = statuses.Where(Ended.Contains).ToList() is { Count: > 0 } ended ? ended : null,
            Open = statuses.Any(Open.Contains),
            Mode = mode,
            Trigger = trigger,
            From = q.From,
            To = q.To,
            MinCost = q.MinCost,
            MaxCost = q.MaxCost,
            Cursor = q.Cursor,
            Limit = limit,
        };

        // A page of the runs the caller may see: the store's pages are read until the page is full, since a run the caller may not see, or one
        // whose state the component reports otherwise than asked, is left out after it is read.
        var seen = new Visibility(this, caller);
        var items = new List<RunView>();
        var cursor = query.Cursor;
        var more = true;
        for (var reads = 0; reads < 10 && more && items.Count < limit; reads++)
        {
            var page = await list.ListAsync(principal.Workspace, query with { Cursor = cursor, Limit = Math.Max(limit, 50) }, ct);
            var scanned = 0;
            foreach (var item in page.Items)
            {
                scanned++;
                cursor = PostgreSqlRunList.Cursor.Of(item.Link);
                if (await seen.PrincipalForAsync(item, ct) is { } reader)
                {
                    var info = item.Link.FinalStatus is null ? await StateAsync(reader, item.Link.Run, ct) : null;
                    var view = RunRoutes.View(item.Link, seen.App(item.Link.App), info, null, http, item);
                    if (statuses.Length == 0 || statuses.Contains(view.Status))
                    {
                        items.Add(view);
                    }
                }

                if (items.Count >= limit)
                {
                    break;
                }
            }

            more = scanned < page.Items.Count || page.NextCursor is not null;
        }

        // A page shorter than its limit may still have a next one, when the reading stopped before the end.
        return Results.Ok(new RunPage(items) { NextCursor = more ? cursor : null });
    }

    /// <summary><c>GET /runs/{run}/trace</c>.</summary>
    public async Task<IResult> TraceAsync(string run, CancellationToken ct)
    {
        var read = await ReadTraceAsync(run, ct);
        return read.IsSuccess ? Results.Ok(read.Value.Trace) : read.Error!.ToProblem();
    }

    /// <summary>A run's link and its trace, as the caller may read them; a run the caller may not see is not found.</summary>
    internal async Task<Result<(RunLink Link, RunTrace Trace)>> ReadTraceAsync(string run, CancellationToken ct)
    {
        var resolved = await runs.ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!;
        }

        var (link, app, principal) = resolved.Value;
        var info = await StateAsync(principal, link.Run, ct);
        var status = info is not null ? RunRoutes.StatusOf(info.Status) : link.FinalStatus is { } final ? RunRoutes.FinalStatusOf(final) : "queued";
        var content = await CanReadContentAsync(principal, link, app, ct);
        return (link, await traces.ReadAsync(principal, link, status, content, ct));
    }

    /// <summary><c>POST /runs/{run}/rerun</c>: a new run with the same input on the version the run had, or a flow from its last checkpoint.</summary>
    public async Task<IResult> RerunAsync(HttpContext http, string run, RerunBody? body, CancellationToken ct)
    {
        var resolved = await runs.ResolveAsync(run, ct);
        if (resolved.IsFailure)
        {
            return resolved.Error!.ToProblem();
        }

        var (link, app, principal) = resolved.Value;
        var caller = runs.CallerOf();

        // Who may start the app again: a member as the app's access allows them, a key as the app; a test's builder as themselves.
        if (app is not null)
        {
            var allowed = await AppRunner.AuthoriseAsync(caller, app, permissions, ct);
            if (allowed.IsFailure)
            {
                return allowed.Error!.ToProblem();
            }

            principal = allowed.Value;
        }

        var item = await list.GetAsync(principal.Workspace, link.Run, ct);
        var started = await reruns.RerunAsync(principal, link, item?.Version, body?.FromCheckpoint ?? false, ct);
        if (started.IsFailure)
        {
            return started.Error!.ToProblem();
        }

        var fresh = await list.GetAsync(principal.Workspace, started.Value.Run, ct);
        if (fresh is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The new run's record was not found.").ToProblem();
        }

        var info = await StateAsync(started.Value.Principal, started.Value.Run, ct);
        var view = RunRoutes.View(fresh.Link, app, info, null, http, fresh);
        return Results.Accepted(view.Links.Self, view);
    }

    private async ValueTask<AgentRunInfo?> StateAsync(Principal by, RunId run, CancellationToken ct)
    {
        try
        {
            return await components.GetRunAsync(by, run, ct);
        }
        catch (PlaneException)
        {
            // A component that does not answer, or no longer has the run: the link's record stands.
            return null;
        }
    }

    // Who may read a run's content (L07, section 4.4): the person it answers, a key as its app, and a member who holds ReadRunContent on its app.
    private async ValueTask<bool> CanReadContentAsync(Principal principal, RunLink link, App? app, CancellationToken ct) =>
        principal.Kind != PrincipalKind.User || link.StartedBy == principal.Subject
        || (app is not null && await permissions.CheckAsync(principal, Permission.ReadRunContent, AppResources.Of(app), ct));

    // A kind by its wire name, which is a name of the enumeration in lower case and never a number.
    private static bool TryKind<T>(string name, out T value)
        where T : struct, Enum => Enum.TryParse(name, ignoreCase: true, out value) && Enum.IsDefined(value) && AppKinds.Name(value) == name;

    private static IResult Invalid(string field, string message) =>
        (new Error("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] }).ToProblem();

    // Which runs of a page the caller may see, as RunRoutes resolves one: the apps read once each.
    private sealed class Visibility(RunListRoutes routes, Caller caller)
    {
        private readonly IAppStore _store = routes.apps;
        private readonly IPermissionService _permissions = routes.permissions;

        private readonly Dictionary<Guid, App?> _apps = [];
        private readonly Dictionary<Guid, Principal?> _readers = [];
        private bool? _all;

        public App? App(Guid? id) => id is { } known ? _apps.GetValueOrDefault(known) : null;

        public async ValueTask<Principal?> PrincipalForAsync(RunListItem item, CancellationToken ct)
        {
            var link = item.Link;
            if (link.App is not { } appId)
            {
                return caller.Kind == CallerKind.Member && link.StartedBy == caller.Principal.Subject ? caller.Principal : null;
            }

            if (!_apps.TryGetValue(appId, out var app))
            {
                _apps[appId] = app = await _store.GetAsync(caller.Principal.Workspace, appId, ct);
            }

            if (app is null)
            {
                return null;
            }

            if (caller.Kind == CallerKind.Member)
            {
                if (link.StartedBy == caller.Principal.Subject)
                {
                    return caller.Principal;
                }

                _all ??= await _permissions.CheckAsync(caller.Principal, Permission.ReadAllRuns, null, ct);
                if (_all == true)
                {
                    return caller.Principal;
                }

                if (!_readers.TryGetValue(appId, out var reader))
                {
                    _readers[appId] = reader = await _permissions.CheckAsync(caller.Principal, Permission.ReadRuns, AppResources.Of(app), ct) ? caller.Principal : null;
                }

                return reader;
            }

            var authorised = AppRunner.Authorise(caller, app);
            return authorised.IsSuccess ? authorised.Value : null;
        }
    }
}

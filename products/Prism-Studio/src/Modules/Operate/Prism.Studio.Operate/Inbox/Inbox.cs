using System.Diagnostics;
using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Operate.Inbox;

/// <summary>An item of the inbox (L09, section 3.4).</summary>
public sealed record InboxItemView
{
    /// <summary>The inbox identifier: its queue's prefix and the component's request.</summary>
    public required string Id { get; init; }

    /// <summary><c>toolApproval</c> or <c>question</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The run that waits.</summary>
    public required string RunId { get; init; }

    /// <summary>The component's request identifier.</summary>
    public required string RequestId { get; init; }

    /// <summary>The node of a flow that waits.</summary>
    public string? NodeId { get; init; }

    /// <summary>What is asked: a tool and its arguments, or a question.</summary>
    public JsonElement? Request { get; init; }

    /// <summary>Who may decide.</summary>
    public IReadOnlyList<string> Assignees { get; init; } = [];

    /// <summary>When it was raised.</summary>
    public DateTimeOffset RaisedAt { get; init; }

    /// <summary>Whether the caller may decide or answer it.</summary>
    public bool CanDecide { get; init; }

    /// <summary>When it expires, for an approval step of a flow.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>What happens when it expires.</summary>
    public string? OnExpiry { get; init; }

    /// <summary>The policy that asks for it.</summary>
    public string? Policy { get; init; }

    /// <summary>The app the run is of, by its slug (T11.2).</summary>
    public string? App { get; init; }

    /// <summary>The design run, by its slug (T11.2).</summary>
    public string? Design { get; init; }

    /// <summary>A short title of what is asked (T11.2).</summary>
    public string? Title { get; init; }

    /// <summary>How many must approve it (T11.2).</summary>
    public int RequireApprovers { get; init; } = 1;

    /// <summary>Who else may decide it (T11.2).</summary>
    public IReadOnlyList<string> Others { get; init; } = [];

    /// <summary>Whether it waits in the caller's own test run, which they answer whatever it names (T11.2).</summary>
    public bool OwnTest { get; init; }
}

/// <summary>A page of the inbox, in one order across its queues, with the cursor of the next page (T11.2).</summary>
public sealed record InboxPage(IReadOnlyList<InboxItemView> Items)
{
    /// <summary>The cursor of the next page; null on the last.</summary>
    public string? NextCursor { get; init; }
}

/// <summary>The body of <c>POST /inbox/{id}/decision</c>.</summary>
public sealed record DecisionBody
{
    /// <summary><c>approve</c>, <c>reject</c> or <c>approve_with_modification</c>.</summary>
    public string? Decision { get; init; }

    /// <summary>Why.</summary>
    public string? Comment { get; init; }

    /// <summary>The changed arguments, for <c>approve_with_modification</c>.</summary>
    public JsonElement? Modified { get; init; }
}

/// <summary>The body of <c>POST /inbox/{id}/answer</c>.</summary>
public sealed record InboxAnswerBody
{
    /// <summary>The answer.</summary>
    public JsonElement Values { get; init; }
}

/// <summary>The inbox (T3.5, T7.4, T11.2): one list from three queues, merged by time and not copied: Prism-Agents' pending approvals and questions
/// (<c>ag:</c>), through the agent plane; the approval steps and the questions of flows (<c>wf:</c>), through the run plane; and Studio's own
/// pending changes (<c>st:</c>). Each item with what is asked, its run's app and design, the node, the policy that asked, who else may decide,
/// how many must, and when and how it expires. Each is decided or answered once, by one it is assigned to (<see cref="InboxAssignments"/>), and
/// leaves the open streams when it is.</summary>
public sealed class InboxService(IAgentPlane agents, IWorkspaceContext workspace, TimeProvider? time = null, IRunPlane? runs = null, IInboxRuns? facts = null,
    IPolicyReader? policies = null, IInboxSignals? signals = null, IStudioAuditor? audit = null)
{
    /// <summary>The group that every member who may decide approvals is in, as the approval rules name it.</summary>
    public const string DecidersGroup = InboxAssignments.DecidersGroup;

    // The run plane's name of its component: its questions are in the queue wf.
    private const string WorkflowComponent = "prism-workflow";

    // As many as each queue is asked for: the merged order is over these.
    private const int PerQueue = 200;

    /// <summary>The waiting items of the workspace that the caller may see, in one order: by when they were raised, then by identifier; a page
    /// follows the cursor of the one before whatever arrives meanwhile.</summary>
    public async Task<Result<InboxPage>> ListAsync(int limit, CancellationToken ct, IEnumerable<Publishing.IPendingChanges>? changes = null, string? cursor = null)
    {
        var principal = Member();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        DateTimeOffset afterAt = default;
        var afterId = string.Empty;
        if (cursor is not null && !InboxCursor.TryRead(cursor, out afterAt, out afterId))
        {
            return Invalid("cursor", "The cursor is not one this inbox gave.");
        }

        var items = (await agents.ListApprovalsAsync(principal.Value, new ApprovalQuery { Limit = PerQueue }, ct)).ToList();
        if (runs is { IsAvailable: true })
        {
            items.AddRange(await runs.ListApprovalsAsync(principal.Value, new ApprovalQuery { Limit = PerQueue }, ct));
            items.AddRange(await runs.ListRequestsAsync(principal.Value, new ApprovalQuery { Limit = PerQueue }, ct));
        }

        var known = await FactsAsync(principal.Value.Workspace, items.Select(i => i.Run), ct);
        var ownTests = await OwnTestsAsync(ct);
        var views = items.Select(i => View(i, principal.Value, known.GetValueOrDefault(i.Run), ownTests)).ToList();
        foreach (var source in changes ?? [])
        {
            views.AddRange((await source.ListAsync(ct)).Select(View));
        }

        foreach (var kind in views.GroupBy(v => v.Kind, StringComparer.Ordinal))
        {
            StudioInstruments.InboxWaiting.Record(kind.Count(), new KeyValuePair<string, object?>(StudioInstruments.KindAttribute, kind.Key));
        }

        var size = Math.Clamp(limit, 1, 200);
        var ordered = views.OrderBy(v => v.RaisedAt).ThenBy(v => v.Id, StringComparer.Ordinal)
            .Where(v => cursor is null || InboxCursor.IsAfter(v.RaisedAt, v.Id, afterAt, afterId)).Take(size + 1).ToList();
        var page = ordered.Take(size).ToList();
        return new InboxPage(page) { NextCursor = ordered.Count > size ? InboxCursor.After(page[^1].RaisedAt, page[^1].Id) : null };
    }

    private async Task<IReadOnlyDictionary<RunId, InboxRunFacts>> FactsAsync(WorkspaceId ws, IEnumerable<RunId> ofRuns, CancellationToken ct) =>
        facts is null ? new Dictionary<RunId, InboxRunFacts>() : await facts.FindAsync(ws, [.. ofRuns.Distinct()], ct);

    private async Task<bool> OwnTestsAsync(CancellationToken ct) => policies is null || (await policies.GetWorkspacePolicyAsync(ct)).Policy.BuildersMayDecideOwnTests;

    /// <summary>The prefix of Studio's own pending changes (T6.6).</summary>
    public const string StudioQueue = "st";

    /// <summary>Decides a tool approval, once.</summary>
    public async Task<Result<InboxItemView>> DecideAsync(string id, DecisionBody? body, CancellationToken ct, IEnumerable<Publishing.IPendingChanges>? changes = null)
    {
        // Studio's own pending changes (st:) are approved or rejected, never modified.
        ArgumentNullException.ThrowIfNull(id);
        if (id.StartsWith(StudioQueue + ":", StringComparison.Ordinal))
        {
            if (body?.Decision is not ("approve" or "reject"))
            {
                return Invalid("decision", "A pending change is approved or rejected.");
            }

            if (!Guid.TryParse(id[(StudioQueue.Length + 1)..], out var change))
            {
                return StudioErrors.Create(StudioErrors.NotFound, "There is no such item.");
            }

            // The queue that holds the change decides it: the publications of T6.6, the live versions of T9.3.
            foreach (var source in changes ?? [])
            {
                if (await source.HoldsAsync(change, ct))
                {
                    var decided = await source.DecideAsync(change, body.Decision == "approve", body.Comment, ct);
                    return decided.IsSuccess ? View(decided.Value!) : decided.Error!;
                }
            }

            return StudioErrors.Create(StudioErrors.NotFound, "There is no such item.");
        }

        var verdict = body?.Decision switch
        {
            "approve" => ApprovalVerdict.Approve,
            "reject" => ApprovalVerdict.Reject,
            "approve_with_modification" => ApprovalVerdict.ApproveWithModification,
            _ => (ApprovalVerdict?)null,
        };
        if (verdict is null)
        {
            return Invalid("decision", "decision is approve, reject or approve_with_modification.");
        }

        if (verdict == ApprovalVerdict.ApproveWithModification && body!.Modified is not { ValueKind: JsonValueKind.Object })
        {
            return Invalid("modified", "An approval with modification carries the modified arguments as an object.");
        }

        if (id.StartsWith(InboxIds.Workflow + ":", StringComparison.Ordinal))
        {
            return await DecideStepAsync(id, verdict.Value, body!, ct);
        }

        var found = await FindAsync(id, PendingKind.ToolApproval, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (principal, item) = found.Value;
        var decider = await DeciderAsync(principal, item, ct);
        try
        {
            await agents.DecideAsync(decider, item.Run, item.Id, new ApprovalDecision(verdict.Value, principal.Subject)
            {
                Reason = body!.Comment,
                Modified = body.Modified?.Clone(),
                DeciderGroups = decider.Groups,
            }, ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict or ErrorKind.Forbidden)
        {
            return exception.Error.Kind == ErrorKind.Forbidden ? exception.Error : AlreadyDecided();
        }

        // A step that several must approve waits for the others after this approval: it stays in the inbox.
        var waits = (await agents.GetPendingAsync(principal, item.Run, ct)).Any(p => p.Id == item.Id);
        await DecidedAsync(principal, item, id, body!.Decision!, ct, waits);
        return View(item, principal) with { CanDecide = false };
    }

    // An approval step of a flow, decided through the run plane once, by one it is assigned to.
    private async Task<Result<InboxItemView>> DecideStepAsync(string id, ApprovalVerdict verdict, DecisionBody body, CancellationToken ct)
    {
        var principal = Member();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        if (runs is null || !InboxIds.TryRead(id, out _, out var run, out var approvalId))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such item in the inbox.");
        }

        var item = (await runs.ListApprovalsAsync(principal.Value, new ApprovalQuery { Run = run, Limit = 200 }, ct)).FirstOrDefault(p => p.Id == approvalId);
        if (item is null)
        {
            return (await runs.ListRequestsAsync(principal.Value, new ApprovalQuery { Limit = 200 }, ct)).Any(p => p.Run == run && p.Id == approvalId)
                ? Invalid("id", "The item is a question: answer it.")
                : AlreadyDecided();
        }

        if (!await MayDecideAsync(principal.Value, item, ct))
        {
            return StudioErrors.Create(StudioErrors.InboxNotAssigned, "The item is assigned to others.");
        }

        var decider = await DeciderAsync(principal.Value, item, ct);
        try
        {
            await runs.DecideAsync(decider, approvalId, new ApprovalDecision(verdict, principal.Value.Subject)
            {
                Reason = body.Comment,
                Modified = body.Modified?.Clone(),
                DeciderGroups = decider.Groups,
            }, ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict or ErrorKind.Forbidden or ErrorKind.Validation)
        {
            return exception.Error.Kind == ErrorKind.NotFound ? AlreadyDecided() : exception.Error;
        }

        var waits = (await runs.ListApprovalsAsync(principal.Value, new ApprovalQuery { Run = run, Limit = 200 }, ct)).Any(p => p.Id == approvalId);
        await DecidedAsync(principal.Value, item, id, body.Decision!, ct, waits);
        return View(item, principal.Value) with { CanDecide = false };
    }

    /// <summary>Answers a question, once.</summary>
    public async Task<Result<InboxItemView>> AnswerAsync(string id, InboxAnswerBody? body, CancellationToken ct)
    {
        if (body is null || body.Values.ValueKind == JsonValueKind.Undefined)
        {
            return Invalid("values", "The answer needs values.");
        }

        ArgumentNullException.ThrowIfNull(id);
        if (id.StartsWith(InboxIds.Workflow + ":", StringComparison.Ordinal))
        {
            return await AnswerStepAsync(id, body, ct);
        }

        var found = await FindAsync(id, PendingKind.Question, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var (principal, item) = found.Value;
        try
        {
            await agents.AnswerAsync(principal, item.Run, item.Id, body.Values.Clone(), ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict)
        {
            return AlreadyDecided();
        }

        await DecidedAsync(principal, item, id, "answer", ct);
        return View(item, principal) with { CanDecide = false };
    }

    // A question of a flow's node, answered through the run plane once, by one it is assigned to; the run plane checks the answer against the
    // node's form.
    private async Task<Result<InboxItemView>> AnswerStepAsync(string id, InboxAnswerBody body, CancellationToken ct)
    {
        var principal = Member();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        if (runs is null || !InboxIds.TryRead(id, out _, out var run, out var requestId))
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such item in the inbox.");
        }

        var item = (await runs.ListRequestsAsync(principal.Value, new ApprovalQuery { Limit = 200 }, ct)).FirstOrDefault(p => p.Run == run && p.Id == requestId);
        if (item is null)
        {
            return (await runs.ListApprovalsAsync(principal.Value, new ApprovalQuery { Run = run, Limit = 200 }, ct)).Any(p => p.Id == requestId)
                ? Invalid("id", "The item is an approval: decide it.")
                : AlreadyDecided();
        }

        if (!await MayDecideAsync(principal.Value, item, ct))
        {
            return StudioErrors.Create(StudioErrors.InboxNotAssigned, "The item is assigned to others.");
        }

        var instance = item.Request.ValueKind == JsonValueKind.Object && item.Request.TryGetProperty("instanceId", out var named) && named.ValueKind == JsonValueKind.String
            ? named.GetString()!
            : (await FactsAsync(principal.Value.Workspace, [run], ct)).GetValueOrDefault(run)?.ComponentRef ?? run.Value;
        try
        {
            await runs.RespondAsync(principal.Value, instance, requestId, body.Values.Clone(), ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict or ErrorKind.Validation)
        {
            return exception.Error.Kind == ErrorKind.Validation ? exception.Error : AlreadyDecided();
        }

        await DecidedAsync(principal.Value, item, id, "answer", ct);
        return View(item, principal.Value) with { CanDecide = false };
    }

    /// <summary>Whether a principal may decide an item, with no run's facts (<see cref="InboxAssignments.MayDecide"/>).</summary>
    public static bool MayDecide(Principal principal, PendingItem item) => InboxAssignments.MayDecide(principal, item);

    // Whether a principal may decide an item, with its run's facts and the workspace's rule on a builder's own tests.
    private async Task<bool> MayDecideAsync(Principal principal, PendingItem item, CancellationToken ct) =>
        InboxAssignments.MayDecide(principal, item, (await FactsAsync(principal.Workspace, [item.Run], ct)).GetValueOrDefault(item.Run), await OwnTestsAsync(ct));

    // Who decides in the component's eyes: the caller; for the caller's own test, which the item's assignees would not let them decide, the
    // caller with the groups the item names, which Studio vouches for and records (studio.inbox.own_test_decided).
    private async Task<Principal> DeciderAsync(Principal principal, PendingItem item, CancellationToken ct)
    {
        var run = (await FactsAsync(principal.Workspace, [item.Run], ct)).GetValueOrDefault(item.Run);
        if (!InboxAssignments.IsOwnTest(principal, run) || InboxAssignments.MayDecide(principal, item, run, ownTests: false))
        {
            return principal;
        }

        var named = item.Assignees.Where(a => a.StartsWith("group:", StringComparison.Ordinal)).Select(a => a[6..]);
        return principal with { Groups = [.. principal.Groups.Concat(named).Distinct(StringComparer.Ordinal)] };
    }

    // After a decision or an answer: the waiting time, the item gone from the open streams and the notifications, and a decision of the caller's
    // own test recorded as such where it was theirs only as the run's starter.
    private async Task DecidedAsync(Principal principal, PendingItem item, string id, string decision, CancellationToken ct, bool stillWaits = false)
    {
        if (!stillWaits)
        {
            Waited(item);
            if (signals is not null)
            {
                await signals.RemovedAsync(principal.Workspace, item.Run, id, ct);
            }
        }

        var run = (await FactsAsync(principal.Workspace, [item.Run], ct)).GetValueOrDefault(item.Run);
        if (audit is not null && InboxAssignments.IsOwnTest(principal, run) && !InboxAssignments.MayDecide(principal, item, run, ownTests: false))
        {
            var (kind, actor) = AuditActors.Of(principal);
            await audit.RecordAsync(principal.Workspace, new AuditEntry(kind, actor, "studio.inbox.own_test_decided", "run", item.Run.Value, "success",
                (time ?? TimeProvider.System).GetUtcNow())
            {
                Details = new Dictionary<string, string> { ["item"] = id, ["decision"] = decision },
                TraceId = Activity.Current?.TraceId.ToString(),
            }, ct);
        }
    }

    private async Task<Result<(Principal Principal, PendingItem Item)>> FindAsync(string id, PendingKind kind, CancellationToken ct)
    {
        var principal = Member();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        if (!InboxIds.TryRead(id, out var queue, out var run, out var requestId) || queue != InboxIds.Agents)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such item in the inbox.");
        }

        AgentRunInfo? info;
        try
        {
            info = await agents.GetRunAsync(principal.Value, run, ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind == ErrorKind.NotFound)
        {
            info = null;
        }

        if (info is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such item in the inbox.");
        }

        var item = (await agents.GetPendingAsync(principal.Value, run, ct)).FirstOrDefault(p => p.Id == requestId);
        if (item is null)
        {
            return AlreadyDecided();
        }

        if (item.Kind != kind)
        {
            return Invalid("id", kind == PendingKind.Question ? "The item is an approval: decide it." : "The item is a question: answer it.");
        }

        if (!await MayDecideAsync(principal.Value, item, ct))
        {
            return StudioErrors.Create(StudioErrors.InboxNotAssigned, "The item is assigned to others.");
        }

        return (principal.Value, item);
    }

    // prism.studio.inbox.wait.duration (design 09, section 4): from the item's arrival to its decision or answer.
    private void Waited(PendingItem item)
    {
        if (item.RaisedAt != default)
        {
            StudioInstruments.InboxWait.Record(((time ?? TimeProvider.System).GetUtcNow() - item.RaisedAt).TotalSeconds,
                new KeyValuePair<string, object?>(StudioInstruments.KindAttribute, item.Kind switch
                {
                    PendingKind.Question => "question",
                    PendingKind.StepApproval => "stepApproval",
                    _ => "toolApproval",
                }));
        }
    }

    private Result<Principal> Member()
    {
        var principal = workspace.RequirePrincipal();
        return workspace.IsKey || principal.Kind != PrincipalKind.User
            ? StudioErrors.Create(StudioErrors.AuthForbidden, "The inbox is for people: a key cannot read or decide it.")
            : principal;
    }

    // What a pending change asks, for the person who decides it: where it is and who asked, then what it asks: a publication's draft hash and
    // notes, or a live version's app, versions and reason.
    private static JsonElement RequestOf(Publishing.PendingChange change)
    {
        var request = new System.Text.Json.Nodes.JsonObject
        {
            ["solution"] = change.Solution,
            ["design"] = change.Design,
            ["requestedBy"] = change.RequestedBy,
        };
        if (change.Kind == "publication")
        {
            request["draftHash"] = null;
            request["notes"] = null;
        }

        if (change.Request is { ValueKind: JsonValueKind.Object } asked)
        {
            foreach (var property in asked.EnumerateObject())
            {
                request[property.Name] = System.Text.Json.Nodes.JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return System.Text.Json.JsonSerializer.SerializeToElement(request);
    }

    private static InboxItemView View(Publishing.PendingChange change) => new()
    {
        Id = $"{StudioQueue}:{change.Id:D}",
        Kind = change.Kind,
        RunId = string.Empty,
        RequestId = change.Id.ToString("D"),
        Request = RequestOf(change),
        Assignees = change.Approvers,
        RaisedAt = change.RequestedAt,
        CanDecide = change.CanDecide,
    };

    private static InboxItemView View(PendingItem item, Principal principal, InboxRunFacts? run = null, bool ownTests = true) => new()
    {
        App = run?.App,
        Design = run?.Design,
        Title = Title(item),
        RequireApprovers = item.RequiredApprovers,
        Others = InboxAssignments.Others(item, principal),
        OwnTest = InboxAssignments.IsOwnTest(principal, run),
        Id = InboxIds.For(item.Kind == PendingKind.StepApproval || item.Component == WorkflowComponent ? InboxIds.Workflow : InboxIds.Agents, item.Run, item.Id),
        Kind = item.Kind switch
        {
            PendingKind.Question => "question",
            PendingKind.StepApproval => "stepApproval",
            _ => "toolApproval",
        },
        ExpiresAt = item.ExpiresAt,
        OnExpiry = item.OnExpiry,
        Policy = item.Policy,
        RunId = item.Run.Value,
        RequestId = item.Id,
        NodeId = item.NodeId,
        Request = item.Request.ValueKind == JsonValueKind.Undefined ? null : item.Request,
        Assignees = item.Assignees,
        RaisedAt = item.RaisedAt,
        CanDecide = InboxAssignments.MayDecide(principal, item, run, ownTests),
    };

    // What is asked, in a few words: a step's title, a tool's name, a question's prompt.
    private static string? Title(PendingItem item)
    {
        var request = item.Request;
        if (request.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var name in (string[])["title", "tool", "question", "prompt"])
        {
            if (request.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
            {
                return text.Length <= 200 ? text : text[..200];
            }
        }

        return null;
    }

    private static Error AlreadyDecided() => StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The item was decided already.");

    private static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;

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
}

/// <summary>A page of the inbox.</summary>
public sealed record InboxPage(IReadOnlyList<InboxItemView> Items);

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

/// <summary>The inbox (T3.5, T7.4): Prism-Agents' pending approvals and questions in the caller's workspace, through the agent plane; the approval
/// steps of flows (<c>wf:</c>), through the run plane, with their question, details, assignees, policy and expiry; and Studio's own pending
/// changes (<c>st:</c>). Each is decided or answered once, and only by one it is assigned to.</summary>
public sealed class InboxService(IAgentPlane agents, IWorkspaceContext workspace, TimeProvider? time = null, IRunPlane? runs = null)
{
    /// <summary>The group that every member who may decide approvals is in, as the approval rules name it.</summary>
    public const string DecidersGroup = "studio-deciders";

    /// <summary>The waiting items of the workspace that the caller may see.</summary>
    public async Task<Result<InboxPage>> ListAsync(int limit, CancellationToken ct, IEnumerable<Publishing.IPendingChanges>? changes = null)
    {
        var principal = Member();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        var items = await agents.ListApprovalsAsync(principal.Value, new ApprovalQuery { Limit = Math.Clamp(limit, 1, 200) }, ct);
        var views = items.Select(i => View(i, principal.Value)).ToList();
        if (runs is { IsAvailable: true })
        {
            views.AddRange((await runs.ListApprovalsAsync(principal.Value, new ApprovalQuery { Limit = Math.Clamp(limit, 1, 200) }, ct)).Select(i => View(i, principal.Value)));
        }

        foreach (var source in changes ?? [])
        {
            views.AddRange((await source.ListAsync(ct)).Select(View));
        }

        return new InboxPage([.. views.OrderBy(v => v.RaisedAt).Take(Math.Clamp(limit, 1, 200))]);
    }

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
        try
        {
            await agents.DecideAsync(principal, item.Run, item.Id, new ApprovalDecision(verdict.Value, principal.Subject)
            {
                Reason = body!.Comment,
                Modified = body.Modified?.Clone(),
                DeciderGroups = principal.Groups,
            }, ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict)
        {
            return AlreadyDecided();
        }

        Waited(item);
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
            return AlreadyDecided();
        }

        if (!MayDecide(principal.Value, item))
        {
            return StudioErrors.Create(StudioErrors.InboxNotAssigned, "The item is assigned to others.");
        }

        try
        {
            await runs.DecideAsync(principal.Value, approvalId, new ApprovalDecision(verdict, principal.Value.Subject)
            {
                Reason = body.Comment,
                Modified = body.Modified?.Clone(),
                DeciderGroups = principal.Value.Groups,
            }, ct);
        }
        catch (PlaneException exception) when (exception.Error.Kind is ErrorKind.NotFound or ErrorKind.Conflict or ErrorKind.Forbidden or ErrorKind.Validation)
        {
            return exception.Error.Kind == ErrorKind.NotFound ? AlreadyDecided() : exception.Error;
        }

        Waited(item);
        return View(item, principal.Value) with { CanDecide = false };
    }

    /// <summary>Answers a question, once.</summary>
    public async Task<Result<InboxItemView>> AnswerAsync(string id, InboxAnswerBody? body, CancellationToken ct)
    {
        if (body is null || body.Values.ValueKind == JsonValueKind.Undefined)
        {
            return Invalid("values", "The answer needs values.");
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

        Waited(item);
        return View(item, principal) with { CanDecide = false };
    }

    /// <summary>Whether a principal may decide an item: it holds the permission, and the item names no one or names the principal or one of its
    /// groups.</summary>
    public static bool MayDecide(Principal principal, PendingItem item)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(item);
        if (!principal.Permissions.Contains(item.Kind == PendingKind.Question ? "runs.answer" : "approvals.decide"))
        {
            return false;
        }

        if (item.Assignees.Count == 0)
        {
            return true;
        }

        var groups = principal.Groups.Append(DecidersGroup).ToHashSet(StringComparer.Ordinal);
        return item.Assignees.Any(a => a == principal.Subject || a == "user:" + principal.Subject || groups.Contains(a)
            || (a.StartsWith("group:", StringComparison.Ordinal) && groups.Contains(a[6..])));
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

        if (!MayDecide(principal.Value, item))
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

    private static InboxItemView View(PendingItem item, Principal principal) => new()
    {
        Id = InboxIds.For(item.Kind == PendingKind.StepApproval ? InboxIds.Workflow : InboxIds.Agents, item.Run, item.Id),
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
        CanDecide = MayDecide(principal, item),
    };

    private static Error AlreadyDecided() => StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The item was decided already.");

    private static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

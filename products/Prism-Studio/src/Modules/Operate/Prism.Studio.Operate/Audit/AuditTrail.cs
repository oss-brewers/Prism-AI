using System.Globalization;
using System.Text.Json;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Audit;

/// <summary>An audit record as the API shows it (L09, section 3.7): who did what to what, and how it ended. Details never hold content or a
/// secret's value (L08, section 7).</summary>
public sealed record AuditItem(string Id, long Sequence, DateTimeOffset At, string ActorKind, string Actor, string Action, string Target, string TargetId, string Outcome)
{
    /// <summary>The run, when the record belongs to one.</summary>
    public string? Run { get; init; }

    /// <summary>The trace.</summary>
    public string? TraceId { get; init; }

    /// <summary>Details: a hash, a count, a name.</summary>
    public IReadOnlyDictionary<string, string>? Details { get; init; }

    /// <summary>The record's hash in its chain.</summary>
    public string? Hash { get; init; }
}

/// <summary>What to search for (design 09, section 2.4): by actor, action, target, run and period. A period's ends are instants or dates; a date
/// as its end means the whole of that day.</summary>
public sealed record AuditFilter
{
    /// <summary>The actor's identifier, as the records name it.</summary>
    public string? Actor { get; init; }

    /// <summary>One action.</summary>
    public string? Action { get; init; }

    /// <summary>The target's kind, or <c>kind:id</c>.</summary>
    public string? Target { get; init; }

    /// <summary>One run.</summary>
    public string? Run { get; init; }

    /// <summary>From, inclusive.</summary>
    public string? From { get; init; }

    /// <summary>To, inclusive.</summary>
    public string? To { get; init; }
}

/// <summary>A period of the chain, to verify or export.</summary>
public sealed record AuditPeriod
{
    /// <summary>From, inclusive: an instant or a date.</summary>
    public string? From { get; init; }

    /// <summary>To, inclusive: an instant or a date.</summary>
    public string? To { get; init; }
}

/// <summary>The outcome of verifying the chain over a period.</summary>
/// <param name="Valid">Whether every record checked follows from the one before it.</param>
/// <param name="Checked">How many records were checked.</param>
public sealed record AuditVerifyResult(bool Valid, long Checked)
{
    /// <summary>The sequence of the first record that breaks the chain.</summary>
    public string? FirstBreak { get; init; }

    /// <summary>Why it breaks there, in the audit store's words.</summary>
    public string? Reason { get; init; }
}

/// <summary>The workspace's audit trail, read from the deployment's one audit store through the agent plane (design 09, section 2.4; L08, section
/// 7): a search, verification of the chain, and an export run by the audit store, followed as an operation. Administrators and the owner only
/// (<c>ReadAudit</c>, L08, section 3.2), never a key.</summary>
public sealed class AuditTrailService(IAgentPlane agents, IWorkspaceContext workspace, AuditExportStore exports, IJobQueue jobs, TimeProvider time)
{
    /// <summary>The queue of the audit store's operations.</summary>
    public const string Queue = "operate";

    /// <summary>The job of an export.</summary>
    public const string ExportJob = "audit.export";

    /// <summary>The most records one search reads from the store before it answers with what it found and a cursor to go on from.</summary>
    public const int ScanLimit = 5000;

    private const string Invalid = "studio.validation";

    /// <summary>The records that match, oldest first, from the cursor on. A page may be shorter than the limit and still have a cursor: the search
    /// stopped at <see cref="ScanLimit"/>.</summary>
    public async Task<Result<Page<AuditItem>>> SearchAsync(AuditFilter filter, string? cursor, int limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var principal = Reader();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        if (!TryCursor(cursor, out var from))
        {
            return Error("cursor", "The cursor is not one this route gave.");
        }

        var period = Period(filter.From, filter.To);
        if (period.IsFailure)
        {
            return period.Error!;
        }

        var (since, until) = period.Value;
        var run = filter.Run is { Length: > 0 } r ? new RunId(r) : (RunId?)null;
        var wanted = Math.Clamp(limit, 1, 200);
        var items = new List<AuditItem>(wanted);
        long? next = from;
        var scanned = 0;
        while (next is { } at && items.Count < wanted && scanned < ScanLimit)
        {
            var page = await agents.QueryAuditAsync(principal.Value, new AuditQuery { FromSequence = at, Action = Blank(filter.Action), Run = run, Limit = 200 }, ct);
            next = page.NextSequence;
            foreach (var record in page.Records)
            {
                scanned++;
                if (until is { } end && record.Entry.At >= end)
                {
                    // The chain is in order of time: nothing later can be in the period.
                    next = null;
                    break;
                }

                if (Matches(filter, since, record))
                {
                    items.Add(Item(record));
                    if (items.Count == wanted)
                    {
                        // Go on after this record, unless it was the chain's last.
                        next = ReferenceEquals(record, page.Records[^1]) && page.NextSequence is null ? null : record.Sequence + 1;
                        break;
                    }
                }
            }
        }

        return new Page<AuditItem>(items, next?.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Verifies the chain over a period, or the whole chain.</summary>
    public async Task<Result<AuditVerifyResult>> VerifyAsync(AuditPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(period);
        var principal = Reader();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        var parsed = Period(period.From, period.To);
        if (parsed.IsFailure)
        {
            return parsed.Error!;
        }

        var range = await RangeAsync(agents, principal.Value, parsed.Value.From, parsed.Value.To, ct);
        if (range is null)
        {
            return new AuditVerifyResult(true, 0);
        }

        var verification = await agents.VerifyAuditAsync(principal.Value, range, ct);
        return new AuditVerifyResult(verification.Intact, verification.Checked)
        {
            FirstBreak = verification.FirstBrokenSequence?.ToString(CultureInfo.InvariantCulture),
            Reason = verification.Reason,
        };
    }

    /// <summary>Starts an export of a period, as an operation that the audit store runs and the caller follows to its file.</summary>
    public async Task<Result<OperationView>> ExportAsync(AuditPeriod period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(period);
        var principal = Reader();
        if (principal.IsFailure)
        {
            return principal.Error!;
        }

        var parsed = Period(period.From, period.To);
        if (parsed.IsFailure)
        {
            return parsed.Error!;
        }

        var ws = workspace.RequireWorkspace();
        var export = await exports.AddAsync(ws, principal.Value, workspace.Role, parsed.Value.From, parsed.Value.To, time.GetUtcNow(), ct);
        await jobs.EnqueueAsync(new JobRequest(Queue, ExportJob, JsonSerializer.SerializeToElement(new { export = export.Id, workspace = ws.Value })) { FairKey = ws.Value }, ct);
        return AuditExportStore.View(ws, export);
    }

    /// <summary>The sequences a period covers, read from the chain: null when no record is in it. A null period is the whole chain.</summary>
    public static async Task<AuditRange?> RangeAsync(IAgentPlane agents, Principal by, DateTimeOffset? since, DateTimeOffset? until, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agents);
        if (since is null && until is null)
        {
            return new AuditRange { FromSequence = 1 };
        }

        long? first = null, last = null, next = 1;
        while (next is { } at)
        {
            var page = await agents.QueryAuditAsync(by, new AuditQuery { FromSequence = at, Limit = 500 }, ct);
            next = page.NextSequence;
            foreach (var record in page.Records)
            {
                if (until is { } end && record.Entry.At >= end)
                {
                    next = null;
                    break;
                }

                if (since is null || record.Entry.At >= since)
                {
                    first ??= record.Sequence;
                    last = record.Sequence;
                }
            }
        }

        return first is { } from ? new AuditRange { FromSequence = from, ToSequence = last } : null;
    }

    /// <summary>A period's two ends: from, inclusive; until, exclusive. A date as the end means the day after it begins.</summary>
    public static Result<(DateTimeOffset? From, DateTimeOffset? To)> Period(string? from, string? to)
    {
        if (!TryInstant(from, endOfDay: false, out var since))
        {
            return Error("from", "From is a date (2026-12-01) or an instant (2026-12-01T09:00:00Z).");
        }

        if (!TryInstant(to, endOfDay: true, out var until))
        {
            return Error("to", "To is a date (2026-12-31) or an instant (2026-12-31T17:00:00Z).");
        }

        if (since is { } a && until is { } b && b <= a)
        {
            return Error("to", "To comes after from.");
        }

        return (since, until);
    }

    private Result<Principal> Reader()
    {
        if (workspace.Principal is not { } principal)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to read the audit trail.");
        }

        return workspace.IsKey || workspace.IsEmbed || workspace.Role is not { } role || !role.IsAtLeast(WorkspaceRole.Admin)
            ? StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads the audit trail.")
            : principal;
    }

    private static bool Matches(AuditFilter filter, DateTimeOffset? since, AuditRecordView record)
    {
        var entry = record.Entry;
        if (since is { } start && entry.At < start)
        {
            return false;
        }

        if (Blank(filter.Actor) is { } actor && entry.ActorId != actor && $"{entry.ActorKind}:{entry.ActorId}" != actor)
        {
            return false;
        }

        if (Blank(filter.Target) is { } target)
        {
            var colon = target.IndexOf(':', StringComparison.Ordinal);
            var (kind, id) = colon < 0 ? (target, null) : (target[..colon], target[(colon + 1)..]);
            if (entry.TargetKind != kind || (id is not null && entry.TargetId != id))
            {
                return false;
            }
        }

        return true;
    }

    private static AuditItem Item(AuditRecordView record) => new(record.Id, record.Sequence, record.Entry.At, record.Entry.ActorKind, record.Entry.ActorId,
        record.Entry.Action, record.Entry.TargetKind, record.Entry.TargetId, record.Entry.Outcome)
    {
        Run = record.Entry.Run?.Value,
        TraceId = record.Entry.TraceId,
        Details = record.Entry.Details.Count > 0 ? record.Entry.Details : null,
        Hash = record.Hash,
    };

    private static bool TryCursor(string? cursor, out long from)
    {
        from = 1;
        return cursor is null || (long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out from) && from >= 1);
    }

    private static bool TryInstant(string? text, bool endOfDay, out DateTimeOffset? instant)
    {
        instant = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
            instant = endOfDay ? start.AddDays(1) : start;
            return true;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            // An instant as the end is inclusive: the period ends just after it.
            instant = endOfDay ? parsed.AddTicks(1) : parsed;
            return true;
        }

        return false;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Error Error(string field, string message) =>
        new(Invalid, message, ErrorKind.Validation) { Fields = [new FieldError(field, Invalid, message)] };
}

using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Domain;

/// <summary>The limits a workspace has of its own for one kind of quota (<c>quotas</c>); without a row the platform's defaults apply.</summary>
internal sealed class QuotaLimit : IWorkspaceOwned
{
    public QuotaLimit(WorkspaceId workspaceId, QuotaKind kind, long? softLimit, long? hardLimit, DateTimeOffset now)
    {
        WorkspaceId = workspaceId;
        Kind = kind;
        SoftLimit = softLimit;
        HardLimit = hardLimit;
        UpdatedAt = now;
    }

    private QuotaLimit()
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public QuotaKind Kind { get; private set; }

    public long? SoftLimit { get; private set; }

    public long? HardLimit { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Change(long? softLimit, long? hardLimit, DateTimeOffset now)
    {
        SoftLimit = softLimit;
        HardLimit = hardLimit;
        UpdatedAt = now;
    }
}

/// <summary>
/// A workspace's counter of one kind of quota for one period (<c>quota_usage</c>): pages and tokens a calendar month, added
/// to by usage and ingestion; and, for a quota measured as a state, a row of no period that only remembers its warning.
/// </summary>
internal sealed class QuotaCounter : IWorkspaceOwned
{
    /// <summary>The period of a quota that is a state rather than a count.</summary>
    public static readonly DateOnly NoPeriod = new(1, 1, 1);

    private QuotaCounter()
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public QuotaKind Kind { get; private set; }

    /// <summary>The first day of the month counted, or <see cref="NoPeriod"/>.</summary>
    public DateOnly PeriodStart { get; private set; }

    public long Used { get; private set; }

    /// <summary>When the soft limit's warning was given in this period, if it was.</summary>
    public DateTimeOffset? WarnedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The first day of the calendar month (UTC) of a moment.</summary>
    public static DateOnly MonthOf(DateTimeOffset at)
    {
        var utc = at.UtcDateTime;
        return new DateOnly(utc.Year, utc.Month, 1);
    }
}

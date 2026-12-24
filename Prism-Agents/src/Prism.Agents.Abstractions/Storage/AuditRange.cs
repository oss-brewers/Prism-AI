namespace Prism.Agents.Storage;

/// <summary>Which records of a tenant's chain to read or verify (design 02, section 3; design 09, section 8.3).</summary>
public sealed record AuditRange
{
    /// <summary>The whole chain.</summary>
    public static AuditRange All { get; } = new();

    /// <summary>The first sequence. Default: 1.</summary>
    public long FromSequence { get; init; } = 1;

    /// <summary>The last sequence; to the end when null.</summary>
    public long? ToSequence { get; init; }

    /// <summary>When set, a read returns the records of this action only. Verification and export do not filter.</summary>
    public string? Action { get; init; }

    /// <summary>When set, a read returns the records of this run only. Verification and export do not filter.</summary>
    public RunId? Run { get; init; }

    /// <summary>Whether the range filters by action or run.</summary>
    public bool Filters => Action is not null || Run is not null;

    /// <summary>Whether a record is in the range, its filters included.</summary>
    /// <param name="record">The record.</param>
    /// <returns>Whether it is.</returns>
    public bool Includes(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.Sequence >= FromSequence && (ToSequence is not { } to || record.Sequence <= to)
            && (Action is null || string.Equals(record.Action, Action, StringComparison.Ordinal))
            && (Run is null || record.Run == Run);
    }
}

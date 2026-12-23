namespace Prism.Agents.Storage;

/// <summary>Which records of a tenant's chain to read or verify (design 02, section 3).</summary>
public sealed record AuditRange
{
    /// <summary>The whole chain.</summary>
    public static AuditRange All { get; } = new();

    /// <summary>The first sequence. Default: 1.</summary>
    public long FromSequence { get; init; } = 1;

    /// <summary>The last sequence; to the end when null.</summary>
    public long? ToSequence { get; init; }
}

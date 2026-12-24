namespace Prism.Agents.Storage;

/// <summary>Which messages of a session to read, in order (design 02, section 3).</summary>
public sealed record MessageRange
{
    /// <summary>Every message.</summary>
    public static MessageRange All { get; } = new();

    /// <summary>The first sequence to read. Default: 0.</summary>
    public long FromSeq { get; init; }

    /// <summary>The sequence to stop before; to the end when null.</summary>
    public long? ToSeq { get; init; }
}

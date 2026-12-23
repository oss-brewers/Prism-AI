namespace Prism.Agents.Storage;

/// <summary>A file to write (design 02, section 4.8; ART-1).</summary>
public sealed record NewFile
{
    /// <summary>The file's name.</summary>
    public required string Name { get; init; }

    /// <summary>The media type, such as <c>text/csv</c>.</summary>
    public required string MediaType { get; init; }

    /// <summary>The run it belongs to; it goes with the run.</summary>
    public RunId? Run { get; init; }

    /// <summary>The session it belongs to.</summary>
    public SessionId? Session { get; init; }

    /// <summary>Where it came from.</summary>
    public FileOrigin Origin { get; init; }

    /// <summary>When it was created.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it may be purged.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

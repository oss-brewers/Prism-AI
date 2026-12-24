namespace Prism.Agents.Storage;

/// <summary>Which of a tenant's files to list, newest first (design 02, section 3).</summary>
public sealed record FileQuery
{
    /// <summary>Files of this run only.</summary>
    public RunId? Run { get; init; }

    /// <summary>Files of this session only.</summary>
    public SessionId? Session { get; init; }

    /// <summary>The most files in the page, from 1 to 200. Default: 50.</summary>
    public int Limit { get; init; } = 50;

    /// <summary>The cursor of the page; the first page when null.</summary>
    public string? Cursor { get; init; }
}

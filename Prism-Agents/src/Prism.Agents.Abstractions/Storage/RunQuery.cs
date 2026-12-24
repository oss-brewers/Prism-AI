using Prism.Agents.Runs;

namespace Prism.Agents.Storage;

/// <summary>Which of a tenant's runs to list, newest first (design 02, section 3).</summary>
public sealed record RunQuery
{
    /// <summary>Runs of this session only.</summary>
    public SessionId? Session { get; init; }

    /// <summary>Runs in this status only.</summary>
    public RunStatus? Status { get; init; }

    /// <summary>Runs of this tree only: the root and every run beneath it (design 04, section 10.1).</summary>
    public RunId? RootRun { get; init; }

    /// <summary>Runs of this agent only.</summary>
    public string? Agent { get; init; }

    /// <summary>Runs created at or after this time only.</summary>
    public DateTimeOffset? CreatedFrom { get; init; }

    /// <summary>Runs created before this time only.</summary>
    public DateTimeOffset? CreatedBefore { get; init; }

    /// <summary>The most runs in the page, from 1 to 200. Default: 50.</summary>
    public int Limit { get; init; } = 50;

    /// <summary>The cursor of the page, from the previous page; the first page when null.</summary>
    public string? Cursor { get; init; }
}

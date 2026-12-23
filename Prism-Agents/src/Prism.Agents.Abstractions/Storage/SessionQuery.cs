namespace Prism.Agents.Storage;

/// <summary>Which of a tenant's sessions to list, newest first (design 02, section 3).</summary>
public sealed record SessionQuery
{
    /// <summary>Sessions of this user only.</summary>
    public UserId? User { get; init; }

    /// <summary>The most sessions in the page, from 1 to 200. Default: 50.</summary>
    public int Limit { get; init; } = 50;

    /// <summary>The cursor of the page; the first page when null.</summary>
    public string? Cursor { get; init; }
}

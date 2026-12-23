namespace Prism.Agents.Storage;

/// <summary>One page of a list, with the cursor of the next (design 04, section 11): keyset pages, stable while records are added.</summary>
/// <typeparam name="T">The record.</typeparam>
/// <param name="Items">The records of the page.</param>
/// <param name="NextCursor">The cursor of the next page; null on the last.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor)
{
    /// <summary>The most records in a page.</summary>
    public const int MaxSize = 200;
}

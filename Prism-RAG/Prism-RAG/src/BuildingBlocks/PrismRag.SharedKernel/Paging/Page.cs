namespace PrismRag.SharedKernel.Paging;

/// <summary>One page of a list.</summary>
/// <typeparam name="T">The type of the items.</typeparam>
/// <param name="Items">The items of this page, in order.</param>
/// <param name="NextCursor">The cursor to send for the next page, or null when this is the last page.</param>
/// <param name="Total">The number of items in the whole list. Only set when the caller asked for it, because counting costs a query.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor = null, long? Total = null)
{
    /// <summary>True when another page follows.</summary>
    public bool HasMore => NextCursor is not null;

    /// <summary>The same page with each item transformed, for example from an entity to its API representation.</summary>
    public Page<TOut> Map<TOut>(Func<T, TOut> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new Page<TOut>([.. Items.Select(map)], NextCursor, Total);
    }
}

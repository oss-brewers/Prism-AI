namespace Prism.Studio.Kernel.Paging;

/// <summary>
/// Which page of a list a caller wants: how many items, and the cursor of the previous page if there was one.
/// <c>default</c> is the first page at the default size.
/// </summary>
public readonly record struct PageRequest
{
    /// <summary>The page size when the caller does not ask for one.</summary>
    public const int DefaultLimit = 30;

    /// <summary>The largest page size a caller may ask for.</summary>
    public const int MaximumLimit = 200;

    private PageRequest(int limit, string? cursor)
    {
        Limit = limit;
        Cursor = cursor;
    }

    /// <summary>The largest number of items to return.</summary>
    public int Limit => field == 0 ? DefaultLimit : field;

    /// <summary>The opaque cursor returned with the previous page, or null for the first page.</summary>
    public string? Cursor { get; }

    /// <summary>
    /// Builds a request from the values a caller sent. A missing limit becomes the default; a limit outside
    /// 1 to <see cref="MaximumLimit"/> is a validation failure; an empty cursor means the first page.
    /// </summary>
    public static Result<PageRequest> Create(int? limit = null, string? cursor = null)
    {
        var size = limit ?? DefaultLimit;
        if (size is < 1 or > MaximumLimit)
        {
            return new ValidationError("limit", $"The limit must be between 1 and {MaximumLimit}.");
        }

        return new PageRequest(size, string.IsNullOrWhiteSpace(cursor) ? null : cursor);
    }
}

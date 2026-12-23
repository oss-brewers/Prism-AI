using System.Globalization;
using System.Text;

namespace Prism.Agents.Storage.InMemory;

/// <summary>Keyset paging, newest first by (creation time, identifier), so that a page is stable while records are added: a cursor names the
/// last record of its page, and the next page starts after it.</summary>
internal static class Keyset
{
    public static Storage.Page<T> Page<T>(IEnumerable<T> items, Func<T, DateTimeOffset> created, Func<T, string> id, int limit, string? cursor)
    {
        if (limit is < 1 or > Storage.Page<T>.MaxSize)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, $"A page holds from 1 to {Storage.Page<T>.MaxSize} records.");
        }

        var ordered = items.OrderByDescending(created).ThenByDescending(id, StringComparer.Ordinal).AsEnumerable();
        if (cursor is not null)
        {
            var (ticks, last) = Decode(cursor);
            ordered = ordered.Where(i => created(i).UtcTicks < ticks || (created(i).UtcTicks == ticks && string.CompareOrdinal(id(i), last) < 0));
        }

        var page = ordered.Take(limit + 1).ToList();
        if (page.Count <= limit)
        {
            return new Storage.Page<T>(page, null);
        }

        page.RemoveAt(limit);
        var end = page[^1];
        return new Storage.Page<T>(page, Encode(created(end).UtcTicks, id(end)));
    }

    private static string Encode(long ticks, string id) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{ticks}|{id}")));

    private static (long Ticks, string Id) Decode(string cursor)
    {
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var bar = text.IndexOf('|', StringComparison.Ordinal);
            return (long.Parse(text.AsSpan(0, bar), NumberStyles.None, CultureInfo.InvariantCulture), text[(bar + 1)..]);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException or OverflowException)
        {
            throw new ArgumentException("The cursor is not one this store wrote.", nameof(cursor), exception);
        }
    }
}

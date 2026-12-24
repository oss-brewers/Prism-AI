using PrismRag.Abstractions.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Outline;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>Reads the bookmarks of a PDF as its outline, depth first, with their levels and the pages they point to.</summary>
public static class PdfOutlineReader
{
    /// <summary>The outline of the document, or an empty list when it has none.</summary>
    public static IReadOnlyList<OutlineEntry> Read(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.TryGetBookmarks(out var bookmarks, false) ? Read(bookmarks.Roots) : [];
    }

    /// <summary>The outline of the given bookmarks.</summary>
    public static IReadOnlyList<OutlineEntry> Read(IReadOnlyList<BookmarkNode> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        var entries = new List<OutlineEntry>();
        Walk(roots, level: 1, entries);
        return entries;
    }

    private static void Walk(IReadOnlyList<BookmarkNode> nodes, int level, List<OutlineEntry> entries)
    {
        foreach (var node in nodes)
        {
            var title = string.Join(' ', (node.Title ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.Length > 0)
            {
                int? page = node is DocumentBookmarkNode { PageNumber: > 0 } target ? target.PageNumber - 1 : null;
                entries.Add(new OutlineEntry(level, title, page));
            }

            Walk(node.Children, level + 1, entries);
        }
    }
}

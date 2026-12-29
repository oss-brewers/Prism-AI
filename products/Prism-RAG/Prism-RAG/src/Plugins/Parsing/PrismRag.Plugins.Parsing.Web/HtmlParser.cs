using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using AngleSharp.Dom;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Plugins.Parsing.Text;
using AngleSharpParser = AngleSharp.Html.Parser.HtmlParser;

namespace PrismRag.Plugins.Parsing.Web;

/// <summary>
/// HTML (design document 05, section 7), read into a DOM by AngleSharp and never run: scripts, styles and other
/// non-content are dropped; with <c>removeBoilerplate</c> (on unless set off) navigation, headers, footers, asides and
/// forms go too, and the main content is the <c>main</c> or <c>article</c> element, or else the body. Headings, lists
/// with their depth, tables with merged cells, preformatted code with its language and paragraphs become blocks;
/// links stay as their text, followed by their address resolved against <c>baseUrl</c> or the page's base.
/// </summary>
public sealed class HtmlParser : TextParserBase
{
    private static readonly HashSet<string> _neverContent = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "noscript", "template", "svg", "canvas", "iframe", "object", "embed", "head" };
    private static readonly HashSet<string> _boilerplate = new(StringComparer.OrdinalIgnoreCase) { "nav", "header", "footer", "aside", "form" };
    private static readonly HashSet<string> _boilerplateRoles = new(StringComparer.OrdinalIgnoreCase) { "navigation", "banner", "contentinfo", "complementary", "search" };
    private static readonly HashSet<string> _blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "main", "blockquote", "figure", "figcaption", "dl", "dt", "dd", "address", "details", "summary", "hr", "br",
    };

    // The elements that end a run of inline text, and those that only separate words within one.
    private static readonly HashSet<string> _breaking = new([.. _blocks, "ul", "ol", "table", "pre", "h1", "h2", "h3", "h4", "h5", "h6"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> _separating = new(StringComparer.OrdinalIgnoreCase) { "br", "li", "td", "th", "tr" };

    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new()
    {
        Id = "web.html",
        DisplayName = "HTML",
        Version = "1.0",
        Formats = ["html", "htm", "xhtml"],
        OptionsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"removeBoilerplate":{"type":"boolean","default":true},"baseUrl":{"type":"string"}},"additionalProperties":false}"""),
    };

    // An address with a scheme of its own. On Unix a rooted path such as "/guide" also reads as an absolute file URI,
    // which a link on a web page never means unless it says "file:".
    private static bool TryAbsolute(string? text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(text, UriKind.Absolute, out uri) && (!uri.IsFile || text!.StartsWith("file:", StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(builder);
        var settings = request.Options.Settings is { ValueKind: JsonValueKind.Object } given ? given : default;
        var removeBoilerplate = settings.ValueKind != JsonValueKind.Object || !settings.TryGetProperty("removeBoilerplate", out var remove) || remove.ValueKind != JsonValueKind.False;
        var document = new AngleSharpParser().ParseDocument(text);
        var baseUrl = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("baseUrl", out var configured) && TryAbsolute(configured.GetString(), out var absolute)
            ? absolute
            : TryAbsolute(document.QuerySelector("base[href]")?.GetAttribute("href"), out var declared) ? declared : null;

        var title = (document.Title ?? string.Empty).Trim();
        var language = document.DocumentElement.GetAttribute("lang");
        foreach (var element in document.QuerySelectorAll(string.Join(',', _neverContent)).ToList())
        {
            element.Remove();
        }

        if (removeBoilerplate)
        {
            foreach (var element in document.All.Where(IsBoilerplate).ToList())
            {
                element.Remove();
            }
        }

        var root = removeBoilerplate ? document.QuerySelector("main") ?? document.QuerySelector("article") ?? document.Body : document.Body;
        var walker = new Walker(builder, baseUrl, cancellationToken);
        if (root is not null)
        {
            walker.Walk(root, listDepth: -1);
            walker.Flush();
        }

        return EmptyInfo with { Title = string.IsNullOrEmpty(title) ? null : title, Language = string.IsNullOrWhiteSpace(language) ? null : language };
    }

    private static bool IsBoilerplate(IElement element) =>
        _boilerplate.Contains(element.LocalName) || (element.GetAttribute("role") is { } role && _boilerplateRoles.Contains(role));

    /// <summary>Walks the DOM in document order, gathering inline text into paragraphs between blocks.</summary>
    private sealed class Walker(DocumentBuilder builder, Uri? baseUrl, CancellationToken cancellationToken)
    {
        private readonly StringBuilder _pending = new();

        public void Walk(INode node, int listDepth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (node)
            {
                case IText text:
                    _pending.Append(text.Data);
                    return;
                case IElement element:
                    Element(element, listDepth);
                    return;
            }
        }

        public void Flush()
        {
            var text = Collapse(_pending.ToString());
            _pending.Clear();
            builder.Paragraph(text);
        }

        private void Element(IElement element, int listDepth)
        {
            switch (element.LocalName)
            {
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    // A heading left open in malformed HTML holds the blocks after it: the heading is its text up to
                    // its first block, and those blocks are read as blocks.
                    Flush();
                    var nodes = element.ChildNodes.ToList();
                    var split = nodes.FindIndex(IsBlockElement);
                    var heading = Collapse(string.Concat(nodes.Take(split < 0 ? nodes.Count : split).Select(node => node is IElement child ? Inline(child) : node.TextContent)));
                    if (heading.Length > 0)
                    {
                        builder.Heading(element.LocalName[1] - '0', heading);
                    }

                    foreach (var rest in nodes.Skip(split < 0 ? nodes.Count : split))
                    {
                        Walk(rest, listDepth);
                    }

                    Flush();
                    return;
                case "ul" or "ol":
                    Flush();
                    foreach (var child in element.Children)
                    {
                        if (child.LocalName == "li")
                        {
                            Item(child, listDepth + 1, element.LocalName == "ol");
                        }
                        else
                        {
                            Walk(child, listDepth + 1);
                        }
                    }

                    Flush();
                    return;
                case "table":
                    Flush();
                    Table(element);
                    return;
                case "pre":
                    Flush();
                    var code = element.QuerySelector("code") ?? element;
                    var language = code.ClassList.FirstOrDefault(name => name.StartsWith("language-", StringComparison.Ordinal))?["language-".Length..] ?? string.Empty;
                    var lines = code.TextContent.ReplaceLineEndings("\n").Trim('\n');
                    builder.Add(order => new CodeBlock(language, lines) { Order = order });
                    return;
                case "a":
                    _pending.Append(Link(element));
                    return;
                case "img":
                    if (element.GetAttribute("alt") is { Length: > 0 } alt)
                    {
                        _pending.Append(' ').Append(alt).Append(' ');
                    }

                    return;
            }

            var isBlock = _blocks.Contains(element.LocalName);
            if (isBlock)
            {
                Flush();
            }

            foreach (var child in element.ChildNodes)
            {
                Walk(child, listDepth);
            }

            if (isBlock)
            {
                Flush();
            }
        }

        private void Item(IElement item, int depth, bool ordered)
        {
            var nested = item.Children.Where(child => child.LocalName is "ul" or "ol").ToList();
            var text = new StringBuilder();
            foreach (var child in item.ChildNodes.Where(child => child is not IElement element || !nested.Contains(element)))
            {
                text.Append(child is IElement { LocalName: "a" } link ? Link(link) : child.TextContent);
            }

            var value = Collapse(text.ToString());
            if (value.Length > 0)
            {
                builder.Add(order => new ListItemBlock(depth, ordered, value) { Order = order });
            }

            foreach (var list in nested)
            {
                Element(list, depth);
            }
        }

        private void Table(IElement table)
        {
            var cells = new List<TableCell>();
            var html = new StringBuilder("<table>");
            var occupied = new HashSet<(int Row, int Column)>();
            var rows = table.QuerySelectorAll("tr").Where(row => row.Closest("table") == table).ToList();
            for (var row = 0; row < rows.Count; row++)
            {
                html.Append("<tr>");
                var column = 0;
                foreach (var cell in rows[row].Children.Where(child => child.LocalName is "td" or "th"))
                {
                    while (occupied.Contains((row, column)))
                    {
                        column++;
                    }

                    var rowSpan = Span(cell, "rowspan");
                    var columnSpan = Span(cell, "colspan");
                    var header = cell.LocalName == "th";
                    var text = Inline(cell);
                    cells.Add(new TableCell(row, column, text, rowSpan, columnSpan, header));
                    for (var spanned = 0; spanned < rowSpan * columnSpan; spanned++)
                    {
                        occupied.Add((row + (spanned / columnSpan), column + (spanned % columnSpan)));
                    }

                    var tag = header ? "th" : "td";
                    html.Append('<').Append(tag);
                    if (rowSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" rowspan=\"{rowSpan}\"");
                    }

                    if (columnSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" colspan=\"{columnSpan}\"");
                    }

                    html.Append('>').Append(WebUtility.HtmlEncode(text)).Append("</").Append(tag).Append('>');
                    column += columnSpan;
                }

                html.Append("</tr>");
            }

            html.Append("</table>");
            var caption = table.QuerySelector("caption") is { } found ? Collapse(found.TextContent) : null;
            builder.Add(order => new TableBlock(html.ToString(), cells, string.IsNullOrEmpty(caption) ? null : caption) { Order = order });
        }

        private static bool IsBlockElement(INode node) => node is IElement element && _breaking.Contains(element.LocalName);

        private static int Span(IElement cell, string attribute) =>
            int.TryParse(cell.GetAttribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out var span) && span is > 1 and <= 1000 ? span : 1;

        private string Inline(IElement element)
        {
            var text = new StringBuilder();
            foreach (var node in element.ChildNodes)
            {
                var separate = node is IElement inner && (_breaking.Contains(inner.LocalName) || _separating.Contains(inner.LocalName));
                if (separate)
                {
                    text.Append(' ');
                }

                text.Append(node is IElement { LocalName: "a" } link ? Link(link) : node is IElement child ? Inline(child) : node.TextContent);
                if (separate)
                {
                    text.Append(' ');
                }
            }

            return Collapse(text.ToString());
        }

        private string Link(IElement link)
        {
            var text = Collapse(link.TextContent);
            var href = link.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#', StringComparison.Ordinal) || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            {
                return text;
            }

            var target = baseUrl is not null && Uri.TryCreate(baseUrl, href, out var resolved) ? resolved.ToString()
                : TryAbsolute(href, out var absolute) ? absolute.ToString() : href;
            return text.Length == 0 ? target : text == target ? text : $"{text} ({target})";
        }

        private static string Collapse(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}

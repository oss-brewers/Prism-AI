using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using CsvHelper;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using MarkdownCodeBlock = Markdig.Syntax.CodeBlock;
using MdHeading = Markdig.Syntax.HeadingBlock;
using MdListItem = Markdig.Syntax.ListItemBlock;
using MdParagraph = Markdig.Syntax.ParagraphBlock;
using MdTableCell = Markdig.Extensions.Tables.TableCell;

namespace PrismRag.Plugins.Parsing.Text;

/// <summary>Plain text: paragraphs separated by blank lines.</summary>
public sealed class PlainTextParser : TextParserBase
{
    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new() { Id = "text.plain", DisplayName = "Plain text", Version = "1.0", Formats = ["txt", "text", "log"] };

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var paragraph in (text ?? string.Empty).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            builder.Paragraph(paragraph);
        }

        return EmptyInfo;
    }
}

/// <summary>
/// Markdown, by its syntax tree: headings, paragraphs, list items with their depth, fenced code with its language,
/// pipe tables, block quotes as paragraphs; the title and author of a YAML front matter.
/// </summary>
public sealed class MarkdownParser : TextParserBase
{
    private static readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UseYamlFrontMatter().UsePipeTables().Build();

    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new() { Id = "text.markdown", DisplayName = "Markdown", Version = "1.0", Formats = ["md", "markdown"] };

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var document = Markdown.Parse(text ?? string.Empty, _pipeline);
        var info = EmptyInfo;
        foreach (var block in document)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block is YamlFrontMatterBlock front)
            {
                info = FrontMatter(front, info);
                continue;
            }

            Add(block, builder, depth: 0);
        }

        return info;
    }

    private static DocumentInfo FrontMatter(YamlFrontMatterBlock front, DocumentInfo info)
    {
        foreach (var line in front.Lines.Lines.Select(line => line.ToString()))
        {
            var separator = line.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var value = line[(separator + 1)..].Trim().Trim('"', '\'');
            info = line[..separator].Trim().ToUpperInvariant() switch
            {
                "TITLE" => info with { Title = value },
                "AUTHOR" => info with { Author = value },
                "LANG" or "LANGUAGE" => info with { Language = value },
                _ => info,
            };
        }

        return info;
    }

    private static void Add(Markdig.Syntax.Block block, DocumentBuilder builder, int depth)
    {
        switch (block)
        {
            case MdHeading heading:
                builder.Heading(heading.Level, Inline(heading.Inline));
                break;
            case MdParagraph paragraph:
                builder.Paragraph(Inline(paragraph.Inline));
                break;
            case ListBlock list:
                foreach (var item in list.OfType<MdListItem>())
                {
                    var text = string.Join(' ', item.OfType<MdParagraph>().Select(paragraph => Inline(paragraph.Inline)));
                    builder.Add(order => new Abstractions.Documents.ListItemBlock(depth, list.IsOrdered, text) { Order = order });
                    foreach (var nested in item.Where(child => child is not MdParagraph))
                    {
                        Add(nested, builder, depth + 1);
                    }
                }

                break;
            case FencedCodeBlock fenced:
                builder.Add(order => new Abstractions.Documents.CodeBlock(fenced.Info ?? string.Empty, Lines(fenced)) { Order = order });
                break;
            case MarkdownCodeBlock code:
                builder.Add(order => new Abstractions.Documents.CodeBlock(string.Empty, Lines(code)) { Order = order });
                break;
            case Table table:
                builder.Table(
                    [.. table.OfType<TableRow>().Select(row => (IReadOnlyList<string>)[.. row.OfType<MdTableCell>().Select(cell => string.Join(' ', cell.OfType<MdParagraph>().Select(paragraph => Inline(paragraph.Inline))))])],
                    table.OfType<TableRow>().FirstOrDefault()?.IsHeader ?? false);
                break;
            case ContainerBlock container:
                foreach (var child in container)
                {
                    Add(child, builder, depth);
                }

                break;
            case LeafBlock leaf when leaf.Inline is not null:
                builder.Paragraph(Inline(leaf.Inline));
                break;
        }
    }

    private static string Lines(LeafBlock block) => string.Join('\n', block.Lines.Lines.Take(block.Lines.Count).Select(line => line.ToString()));

    private static string Inline(ContainerInline? inline)
    {
        var text = new StringBuilder();
        void Walk(Inline? node)
        {
            for (; node is not null; node = node.NextSibling)
            {
                switch (node)
                {
                    case LiteralInline literal:
                        text.Append(literal.Content.ToString());
                        break;
                    case CodeInline code:
                        text.Append(code.Content);
                        break;
                    case LineBreakInline:
                        text.Append(' ');
                        break;
                    case ContainerInline container:
                        Walk(container.FirstChild);
                        break;
                }
            }
        }

        Walk(inline?.FirstChild);
        return text.ToString().Trim();
    }
}

/// <summary>JSON: an array of objects as records; any other value as headings by property with its value.</summary>
public sealed class JsonParser : TextParserBase
{
    private static readonly JsonSerializerOptions _pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new() { Id = "text.json", DisplayName = "JSON", Version = "1.0", Formats = ["json"] };

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text ?? string.Empty, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The file is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object))
            {
                var row = 0;
                foreach (var item in root.EnumerateArray())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fields = item.EnumerateObject().ToDictionary(property => property.Name, property => Value(property.Value), StringComparer.Ordinal);
                    var index = row++;
                    builder.Add(order => new RecordBlock(fields, index) { Order = order });
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    builder.Heading(1, property.Name);
                    Value(property.Value, builder);
                }
            }
            else
            {
                Value(root, builder);
            }
        }

        return EmptyInfo;
    }

    private static string? Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Null => null,
        _ => value.GetRawText(),
    };

    private static void Value(JsonElement value, DocumentBuilder builder)
    {
        if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
        {
            var pretty = JsonSerializer.Serialize(value, _pretty).ReplaceLineEndings("\n");
            builder.Add(order => new Abstractions.Documents.CodeBlock("json", pretty) { Order = order });
        }
        else
        {
            builder.Paragraph(Value(value) ?? "null");
        }
    }
}

/// <summary>
/// XML, read without document type definitions or external entities: repeated elements of simple content under the
/// root as records, anything else as a heading per child of the root with its text or its markup.
/// </summary>
public sealed class XmlParser : TextParserBase
{
    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new() { Id = "text.xml", DisplayName = "XML", Version = "1.0", Formats = ["xml"] };

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text ?? string.Empty), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true });
            document = XDocument.Load(reader);
        }
        catch (XmlException exception)
        {
            throw new PermanentPortException($"The file is not well-formed XML: {exception.Message}", exception);
        }

        var children = document.Root!.Elements().ToList();
        var records = children.Count > 1 && children.All(child => child.Name == children[0].Name && child.Elements().All(field => !field.HasElements));
        var row = 0;
        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (records)
            {
                var fields = child.Attributes().Select(attribute => (Name: "@" + attribute.Name.LocalName, Value: (string?)attribute.Value))
                    .Concat(child.Elements().Select(field => (Name: field.Name.LocalName, Value: (string?)field.Value)))
                    .DistinctBy(field => field.Name, StringComparer.Ordinal)
                    .ToDictionary(field => field.Name, field => field.Value, StringComparer.Ordinal);
                var index = row++;
                builder.Add(order => new RecordBlock(fields, index) { Order = order });
            }
            else
            {
                builder.Heading(1, child.Name.LocalName);
                if (child.HasElements)
                {
                    var markup = child.ToString().ReplaceLineEndings("\n");
                    builder.Add(order => new Abstractions.Documents.CodeBlock("xml", markup) { Order = order });
                }
                else
                {
                    builder.Paragraph(child.Value);
                }
            }
        }

        if (children.Count == 0)
        {
            builder.Paragraph(document.Root.Value);
        }

        return EmptyInfo;
    }
}

/// <summary>
/// CSV and TSV: the delimiter sniffed from the first lines, quoted fields across lines, a header row detected, and the
/// rows as one table or, with the setting <c>mode</c> set to <c>records</c>, as one record each.
/// </summary>
public sealed class CsvParser : TextParserBase
{
    private static readonly char[] _candidates = [',', ';', '\t', '|'];

    /// <inheritdoc />
    public override ParserDescriptor Descriptor { get; } = new()
    {
        Id = "text.csv",
        DisplayName = "CSV and TSV",
        Version = "1.0",
        Formats = ["csv", "tsv"],
        OptionsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string","enum":["table","records"],"default":"table"}},"additionalProperties":false}"""),
    };

    /// <summary>The delimiter of the text: of the candidates, the one each of the first lines holds the same number of times, most often.</summary>
    public static char Sniff(string text, char fallback)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n').Where(line => line.Length > 0).Take(10).ToList();
        var best = (Delimiter: fallback, Count: 0);
        foreach (var candidate in _candidates)
        {
            var counts = lines.Select(line => line.Count(character => character == candidate)).ToList();
            if (counts.Count > 0 && counts.All(count => count == counts[0]) && counts[0] > best.Count)
            {
                best = (candidate, counts[0]);
            }
        }

        return best.Delimiter;
    }

    /// <summary>True when the first row is a header: its cells are all filled, all different, and none a number, and a later row has a number, or every row is text and it repeats in none.</summary>
    public static bool HasHeader(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count < 2)
        {
            return false;
        }

        var first = rows[0];
        if (first.Any(string.IsNullOrWhiteSpace) || first.Distinct(StringComparer.Ordinal).Count() != first.Count || first.Any(IsNumber))
        {
            return false;
        }

        return rows.Skip(1).Any(row => row.Any(IsNumber)) || rows.Skip(1).All(row => !row.SequenceEqual(first, StringComparer.Ordinal));
    }

    /// <inheritdoc />
    protected override DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(builder);
        var delimiter = Sniff(text ?? string.Empty, request.File.Extension.Equals("tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',');
        var rows = new List<IReadOnlyList<string>>();
        try
        {
            var options = new CsvReaderOptions
            {
                Separator = delimiter,
                HasHeader = false,
                AllowLineBreaksInQuotes = true,
                MalformedData = CsvMalformedDataHandling.Throw,
                FieldCountMismatch = CsvFieldCountHandling.Allow,
            };
            using var reader = CsvReader.FromText(text ?? string.Empty, options);
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(index => reader.GetString(index).Trim())]);
            }
        }
        catch (CsvFormatException exception)
        {
            throw new PermanentPortException($"The file is not valid CSV: {exception.Message}", exception);
        }

        var header = HasHeader(rows);
        var records = request.Options.Settings is { ValueKind: JsonValueKind.Object } settings
            && settings.TryGetProperty("mode", out var mode) && mode.GetString() == "records";
        if (!records)
        {
            if (rows.Count > 0)
            {
                builder.Table(rows, header);
            }

            return EmptyInfo;
        }

        var names = header ? rows[0] : [.. Enumerable.Range(1, rows.Max(row => row.Count)).Select(index => string.Create(CultureInfo.InvariantCulture, $"column{index}"))];
        foreach (var (row, index) in rows.Skip(header ? 1 : 0).Select((row, index) => (row, index)))
        {
            var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var column = 0; column < names.Count; column++)
            {
                fields[names[column]] = column < row.Count ? row[column] : null;
            }

            builder.Add(order => new RecordBlock(fields, index) { Order = order });
        }

        return EmptyInfo;
    }

    private static bool IsNumber(string cell) => double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
}

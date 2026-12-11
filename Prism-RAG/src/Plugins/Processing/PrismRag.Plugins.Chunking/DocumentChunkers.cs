using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Chunking;

/// <summary>
/// The chunker of the Manual template (design document 05, section 8.3): the title chunker in group mode at the automatic
/// level; tables and figures are chunks of their own under the heading path of their section, between its text.
/// </summary>
public sealed class ManualChunker : IChunker
{
    private static readonly Dictionary<string, object?> _defaults = new(StringComparer.Ordinal) { ["mode"] = TitleChunkerOptions.Group, ["level"] = "auto" };

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "manual", DisplayName = "Manual", OptionsSchema = TitleChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new TitleChunker().ChunkAsync(document, options with { Settings = TemplateSettings.Merge(options.Settings, _defaults) }, cancellationToken);
    }
}

/// <summary>
/// The chunker of the Paper template (design document 05, section 8.3): the title, the authors and the abstract as one
/// chunk; the sections after them by the title chunker in hierarchy mode at the level of the first section heading; the
/// chunks under a references heading at the priority <see cref="ReferencePriority"/> (<c>Fields.priority</c>), which
/// lowers their rank.
/// </summary>
public sealed partial class PaperChunker : IChunker
{
    /// <summary>The priority of a chunk of the references, as a share of the dataset's.</summary>
    public const double ReferencePriority = 0.2;

    /// <summary>How far into the document the abstract is looked for, in blocks.</summary>
    public const int FrontMatterBlocks = 40;

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "paper", DisplayName = "Paper", OptionsSchema = TitleChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return ChunksAsync(document, options, cancellationToken);
    }

    /// <summary>
    /// The number of blocks of the front matter: through the abstract (a heading and what follows it, or a paragraph that
    /// starts with the word), or else up to the second heading; none for a document without headings or abstract.
    /// </summary>
    public static int FrontMatterLength(IReadOnlyList<Block> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        for (var index = 0; index < Math.Min(blocks.Count, FrontMatterBlocks); index++)
        {
            switch (blocks[index])
            {
                case HeadingBlock heading when Abstract().IsMatch(heading.Text):
                    var next = blocks.Skip(index + 1).TakeWhile(block => block is not HeadingBlock).Count();
                    return index + 1 + next;
                case ParagraphBlock paragraph when Abstract().IsMatch(paragraph.Text):
                    return index + 1;
            }
        }

        var headings = blocks.Select((block, index) => (block, index)).Where(entry => entry.block is HeadingBlock).Select(entry => entry.index).ToList();
        return headings.Count switch
        {
            0 => 0,
            1 => headings[0] == 0 ? blocks.Count : headings[0],
            _ => headings[0] == 0 ? headings[1] : headings[0],
        };
    }

    /// <summary>True for a heading of the references: References, Bibliography, Works cited, Literature, optionally numbered.</summary>
    public static bool IsReferences(string heading) => References().IsMatch(heading);

    private static async IAsyncEnumerable<Chunk> ChunksAsync(ParsedDocument document, ChunkerOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        var front = FrontMatterLength(blocks);
        var sequence = new ChunkSequence(options.Document);
        var frontSegments = SegmentLinearizer.Linearize(document with { Blocks = blocks[..front] });
        var frontText = string.Join('\n', frontSegments.Select(segment => segment.Text.Trim())).Trim();
        if (frontText.Length > 0)
        {
            var tokens = count(frontText);
            var chunk = ChunkText.Create(options.Document, ChunkKind.Text, 0, frontText, frontSegments, [], tokens, tokens > limit ? ChunkText.Prefix(frontText, limit, count) : null);
            if (tokens > limit)
            {
                ChunkText.Warn(chunk, OneChunker.Truncated);
            }

            yield return sequence.Add(chunk);
        }

        var title = TitleChunkerOptions.From(options.Settings);
        var (rest, _) = HeadingDetector.Detect(document with { Blocks = blocks[front..] }, HeadingDetector.Sets(options.Settings), title.MinimumMatches, title.ForceRules);
        var level = rest.Blocks.OfType<HeadingBlock>().Select(heading => (int?)heading.Level).Min() ?? 1;
        var settings = TemplateSettings.Override(
            TemplateSettings.Merge(options.Settings, new Dictionary<string, object?>(StringComparer.Ordinal) { ["level"] = level }),
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = TitleChunkerOptions.Hierarchy, ["forceRules"] = false });
        await foreach (var chunk in new TitleChunker().ChunkAsync(rest, options with { Settings = settings }, cancellationToken).ConfigureAwait(false))
        {
            var added = sequence.Add(chunk);
            if (added.HeadingPath.Any(IsReferences))
            {
                added.Fields[Abstractions.Search.IndexFields.Priority] = ReferencePriority;
            }

            yield return added;
        }
    }

    // The word alone, or followed by a space or a mark such as a full stop, a colon or a dash. The time limits of these
    // expressions guard against backtracking without end; a tenth of a second was exceeded under load by a line that
    // matched at once, so they allow a second.
    [GeneratedRegex(@"^\s*(?:abstract|summary|zusammenfassung|résumé|resumen|riassunto)(?:$|[\s.:—–-])|^\s*摘要", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Abstract();

    [GeneratedRegex(@"^\s*(?:[\dIVXLC]+(?:\.\d+)*\.?\s+)?(?:references|bibliography|works cited|literature cited|literature|literatur|literaturverzeichnis|bibliographie|références|referencias|bibliografia|参考文献)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex References();
}

/// <summary>
/// The chunker of the Book template (design document 05, section 8.3): the table of contents removed, then the title
/// chunker in group mode at the automatic level, whose rule sets find chapters written as "Chapter 3" or numbered.
/// </summary>
public sealed partial class BookChunker : IChunker
{
    private static readonly Dictionary<string, object?> _defaults = new(StringComparer.Ordinal) { ["mode"] = TitleChunkerOptions.Group, ["level"] = "auto" };

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "book", DisplayName = "Book", OptionsSchema = TitleChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return new TitleChunker().ChunkAsync(RemoveContents(document), options with { Settings = TemplateSettings.Merge(options.Settings, _defaults) }, cancellationToken);
    }

    /// <summary>
    /// The document without its table of contents: a heading or paragraph that says Contents (in the supported languages)
    /// and the entries after it, paragraphs and list items each of whose lines ends with a page number, or a table.
    /// </summary>
    public static ParsedDocument RemoveContents(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        var start = blocks.FindIndex(block => block is HeadingBlock or ParagraphBlock && Contents().IsMatch(Text(block)));
        if (start < 0)
        {
            return document;
        }

        var end = start + 1;
        while (end < blocks.Count && (blocks[end] is TableBlock && end == start + 1 || blocks[end] is ParagraphBlock or ListItemBlock && IsEntries(Text(blocks[end]))))
        {
            end++;
        }

        return end == start + 1 ? document : document with { Blocks = [.. blocks[..start], .. blocks[end..]] };
    }

    private static bool IsEntries(string text) => text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).All(line => Entry().IsMatch(line));

    private static string Text(Block block) => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        ListItemBlock item => item.Text,
        _ => string.Empty,
    };

    [GeneratedRegex(@"^\s*(?:(?:table of )?contents|inhalt|inhaltsverzeichnis|table des matières|sommaire|índice|indice|sommario|目录|目次)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Contents();

    [GeneratedRegex(@"^.{1,200}?(?:\s*(?:\.{2,}|…+|·{2,})\s*|\s+)(?:\d{1,4}|[ivxlc]{1,6}|[IVXLC]{1,6})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Entry();
}

/// <summary>
/// The chunker of the Laws template (design document 05, section 8.3): headings found by the rule sets of a document's
/// structure (part, chapter, section, article) and of its numbering, then the title chunker in hierarchy mode at the
/// deepest level found, so that each article is a chunk whose text starts with its full path.
/// </summary>
public sealed class LawsChunker : IChunker
{
    /// <summary>The rule sets tried when the settings name none.</summary>
    public static IReadOnlyList<string> RuleSets { get; } = ["structure", "decimal", "roman"];

    /// <summary>The fewest matches a rule set needs, when the settings give no number.</summary>
    public const int MinimumMatches = 2;

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "laws", DisplayName = "Laws", OptionsSchema = TitleChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var given = TemplateSettings.Merge(options.Settings, new Dictionary<string, object?>(StringComparer.Ordinal) { ["ruleSets"] = RuleSets, ["minimumMatches"] = MinimumMatches });
        var title = TitleChunkerOptions.From(given);
        var (detected, _) = HeadingDetector.Detect(document, HeadingDetector.Sets(given), title.MinimumMatches, title.ForceRules);
        var deepest = detected.Blocks.OfType<HeadingBlock>().Select(heading => (int?)heading.Level).Max() ?? 1;
        var settings = TemplateSettings.Override(
            TemplateSettings.Merge(given, new Dictionary<string, object?>(StringComparer.Ordinal) { ["level"] = deepest }),
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["mode"] = TitleChunkerOptions.Hierarchy, ["forceRules"] = false });
        return new TitleChunker().ChunkAsync(detected, options with { Settings = settings }, cancellationToken);
    }
}

/// <summary>
/// The chunker of the Presentation template (design document 05, section 8.3): one <see cref="ChunkKind.Slide"/> chunk per
/// slide, a slide starting at each heading of level 1 (as the presentation parsers write them), or per page of a paged
/// document; its text is all the text of the slide, its tables included, and its image the slide's first picture.
/// </summary>
public sealed class PresentationChunker : IChunker
{
    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "presentation", DisplayName = "One chunk per slide" };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return Chunks(document, options).ToAsyncEnumerable();
    }

    /// <summary>The slides: the blocks of each page when every block has a place on one, otherwise from one heading of level 1 to the next.</summary>
    public static IReadOnlyList<IReadOnlyList<Block>> Slides(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        if (blocks.Count > 0 && blocks.All(block => block.Position is not null))
        {
            return [.. blocks.GroupBy(block => block.Position!.PageIndex).OrderBy(page => page.Key).Select(page => (IReadOnlyList<Block>)[.. page])];
        }

        var slides = new List<IReadOnlyList<Block>>();
        var current = new List<Block>();
        foreach (var block in blocks)
        {
            if (block is HeadingBlock { Level: 1 } && current.Count > 0)
            {
                slides.Add(current);
                current = [];
            }

            current.Add(block);
        }

        if (current.Count > 0)
        {
            slides.Add(current);
        }

        return slides;
    }

    private static List<Chunk> Chunks(ParsedDocument document, ChunkerOptions options)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var chunks = new List<Chunk>();
        var slides = Slides(document);
        for (var index = 0; index < slides.Count; index++)
        {
            var slide = slides[index];
            var segments = SegmentLinearizer.Linearize(document with { Blocks = slide });
            var image = slide.OfType<FigureBlock>().Select(figure => figure.ImageId).FirstOrDefault();
            var text = string.Join('\n', segments.Select(segment => segment.Text.Trim())).Trim();
            if (text.Length == 0 && image is null)
            {
                continue;
            }

            var number = slide[0].Position is { } position ? position.PageIndex + 1 : index + 1;
            text = text.Length > 0 ? text : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Slide {number}");
            var heading = slide.OfType<HeadingBlock>().FirstOrDefault(block => block.Level == 1)?.Text.Trim();
            var tokens = count(text);
            var chunk = ChunkText.Create(options.Document, ChunkKind.Slide, chunks.Count, text, segments, heading is null ? [] : [heading], tokens, tokens > limit ? ChunkText.Prefix(text, limit, count) : null) with
            {
                ImageId = image,
                Pages = [number],
            };
            if (tokens > limit)
            {
                ChunkText.Warn(chunk, OneChunker.Truncated);
            }

            chunks.Add(chunk);
        }

        return chunks;
    }
}

/// <summary>
/// The chunker of the Picture template (design document 05, section 8.3): one <see cref="ChunkKind.Figure"/> chunk per
/// image, of its caption, its description and its recognised text, with the document's other text after the image it
/// follows; an image without any text is no chunk.
/// </summary>
public sealed class PictureChunker : IChunker
{
    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "picture", DisplayName = "One chunk per picture" };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        return Chunks(document, options).ToAsyncEnumerable();
    }

    private static List<Chunk> Chunks(ParsedDocument document, ChunkerOptions options)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var segments = SegmentLinearizer.Linearize(document);
        var groups = new List<List<Segment>>();
        var before = new List<Segment>();
        foreach (var segment in segments)
        {
            if (segment.Kind == SegmentKind.Figure)
            {
                groups.Add([segment, .. before]);
                before.Clear();
            }
            else if (groups.Count > 0)
            {
                groups[^1].Add(segment);
            }
            else
            {
                before.Add(segment);
            }
        }

        var chunks = new List<Chunk>();
        foreach (var group in groups)
        {
            var text = string.Join('\n', group.Select(segment => segment.Text.Trim()).Where(part => part.Length > 0)).Trim();
            if (text.Length > 0)
            {
                chunks.Add(ChunkText.Create(options.Document, ChunkKind.Figure, chunks.Count, text, group, group[0].HeadingPath, count(text)));
            }
        }

        return chunks;
    }
}

/// <summary>
/// The chunker of the Audio template (design document 05, section 8.3): the token chunker over the segments of the
/// transcript, each chunk with the time it starts and ends, in seconds, as <c>Fields.start</c> and <c>Fields.end</c>.
/// </summary>
public sealed class AudioChunker : IChunker
{
    /// <summary>The field of the time a chunk starts at.</summary>
    public const string StartField = "start";

    /// <summary>The field of the time a chunk ends at.</summary>
    public const string EndField = "end";

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "audio", DisplayName = "Transcript", OptionsSchema = TokenChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var settings = TokenChunkerOptions.From(options.Settings);
        cancellationToken.ThrowIfCancellationRequested();
        return Chunks(document, options, settings).ToAsyncEnumerable();
    }

    private static List<Chunk> Chunks(ParsedDocument document, ChunkerOptions options, TokenChunkerOptions settings)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit;
        var media = new List<MediaSegmentBlock>();
        var segments = new List<Segment>();
        foreach (var block in document.Blocks.OrderBy(block => block.Order).OfType<MediaSegmentBlock>())
        {
            if (SegmentLinearizer.SegmentOf(block, []) is { } segment && !string.IsNullOrWhiteSpace(segment.Text))
            {
                media.Add(block);
                segments.Add(segment);
            }
        }

        var pieces = TokenChunker.Pieces(segments, DelimiterSplitter.Parse(settings.Delimiters), limit, count);
        var chunks = new List<Chunk>();
        foreach (var assembled in new ChunkAssembler(settings with { ChunkSize = Math.Min(settings.ChunkSize, limit) }, count).Assemble(segments, pieces))
        {
            var text = assembled.Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            var covered = assembled.Pieces.Select(piece => piece.Segment).Distinct().Order().ToList();
            var chunk = ChunkText.Create(options.Document, ChunkKind.Text, chunks.Count, text, [.. covered.Select(index => segments[index])], [], count(text));
            chunk.Fields[StartField] = media[covered[0]].Start.TotalSeconds;
            chunk.Fields[EndField] = media[covered[^1]].End.TotalSeconds;
            if (assembled.Pieces.Any(piece => piece.Split))
            {
                ChunkText.Warn(chunk, OversizeSplitter.Warning);
            }

            chunks.Add(chunk);
        }

        return chunks;
    }
}

/// <summary>
/// The chunker of the Email template (design document 05, section 8.3): a chunk of the message's headers, its subject and
/// the lines of sender, recipients and date the email parsers write after it; the body by the token chunker; and each
/// attachment, under the heading the parsers give it ("Attachment: name"), by the token chunker on its own, its chunks under
/// the subject and searched with it.
/// </summary>
public sealed class EmailChunker : IChunker
{
    /// <summary>The start of the heading of an attachment, as the email parsers write it.</summary>
    public const string AttachmentHeading = "Attachment: ";

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "email", DisplayName = "Email", OptionsSchema = TokenChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        return ChunksAsync(document, options, cancellationToken);
    }

    private static async IAsyncEnumerable<Chunk> ChunksAsync(ParsedDocument document, ChunkerOptions options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var blocks = document.Blocks.OrderBy(block => block.Order).ToList();
        var subject = blocks.FirstOrDefault() as HeadingBlock;
        var headerEnd = subject is not null && blocks.Count > 1 && blocks[1] is ParagraphBlock ? 2 : subject is not null ? 1 : 0;
        var sequence = new ChunkSequence(options.Document);
        var subjectText = subject?.Text.Trim();
        if (headerEnd > 0)
        {
            var segments = SegmentLinearizer.Linearize(document with { Blocks = blocks[..headerEnd] });
            var text = string.Join('\n', segments.Select(segment => segment.Text.Trim()));
            var header = ChunkText.Create(options.Document, ChunkKind.Text, 0, text, segments, [], count(text));
            header.Fields["emailPart"] = "header";
            yield return sequence.Add(header);
        }

        IReadOnlyList<string> prefix = subjectText is null ? [] : [subjectText];
        var attachments = blocks.Select((block, index) => (block, index)).Where(entry => entry.index >= headerEnd && entry.block is HeadingBlock heading && heading.Text.StartsWith(AttachmentHeading, StringComparison.Ordinal) && (subject is null || heading.Level == subject.Level + 1)).Select(entry => entry.index).ToList();
        var parts = new List<(List<Block> Blocks, bool Attachment)> { (blocks[headerEnd..(attachments.Count > 0 ? attachments[0] : blocks.Count)], false) };
        for (var index = 0; index < attachments.Count; index++)
        {
            parts.Add((blocks[attachments[index]..(index + 1 < attachments.Count ? attachments[index + 1] : blocks.Count)], true));
        }

        foreach (var (part, attachment) in parts.Where(part => part.Blocks.Count > 0))
        {
            await foreach (var chunk in new TokenChunker().ChunkAsync(document with { Blocks = part }, options, cancellationToken).ConfigureAwait(false))
            {
                var added = sequence.Add(attachment && subjectText is not null && chunk.Kind != ChunkKind.Child ? chunk with { IndexText = $"{subjectText}\n{chunk.IndexText ?? chunk.Text}" } : chunk, prefix);
                added.Fields["emailPart"] = attachment ? "attachment" : "body";
                yield return added;
            }
        }
    }
}

using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Chunking;

/// <summary>A section of a document: its heading, the content directly under it, and the sections within it.</summary>
/// <param name="Level">The level of its heading; 0 for the preface, the content before the first heading.</param>
/// <param name="Path">The headings from the outermost to its own.</param>
/// <param name="Parent">The section it lies in; null for the root.</param>
internal sealed record Section(int Level, IReadOnlyList<string> Path, Section? Parent)
{
    /// <summary>The segment of its heading; null for the root.</summary>
    public Segment? Heading { get; init; }

    /// <summary>The content directly under the heading, before the first section within it.</summary>
    public List<Segment> Content { get; } = [];

    /// <summary>The sections within it, in order.</summary>
    public List<Section> Children { get; } = [];

    /// <summary>Its heading and content, without the sections within it.</summary>
    public IEnumerable<Segment> Own => Heading is null ? Content : [Heading, .. Content];

    /// <summary>Its heading, its content and those of every section within it, in reading order.</summary>
    public IEnumerable<Segment> All => Own.Concat(Children.SelectMany(child => child.All));

    /// <summary>Every section within it, at any depth, in reading order.</summary>
    public IEnumerable<Section> Descendants => Children.SelectMany(child => (IEnumerable<Section>)[child, .. child.Descendants]);
}

/// <summary>
/// The tree of sections of a document (design document 05, section 8.2, step 2): a heading opens a section within the
/// nearest open one of a lower level, so that a skipped level (a level-3 heading under a level-1 one) nests under the
/// level 1; the content before the first heading is the root's, the preface.
/// </summary>
internal static class SectionTreeBuilder
{
    /// <summary>The root of the tree; its own content is the preface.</summary>
    public static Section Build(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = new Section(0, [], null);
        var open = root;
        foreach (var block in document.Blocks.OrderBy(block => block.Order))
        {
            if (block is HeadingBlock heading)
            {
                while (open.Level >= heading.Level && open.Parent is not null)
                {
                    open = open.Parent;
                }

                var path = (IReadOnlyList<string>)[.. open.Path, heading.Text];
                var section = new Section(Math.Max(1, heading.Level), path, open)
                {
                    Heading = SegmentLinearizer.SegmentOf(block, path),
                };
                open.Children.Add(section);
                open = section;
                continue;
            }

            if (SegmentLinearizer.SegmentOf(block, open.Path) is { } segment && !string.IsNullOrWhiteSpace(segment.Text))
            {
                open.Content.Add(segment);
            }
        }

        return root;
    }
}

/// <summary>The settings of the title chunker (FR-CHUNK-005 to 008), beside those of the token chunker, which it splits large sections with.</summary>
/// <param name="Mode"><c>hierarchy</c> or <c>group</c>.</param>
/// <param name="Level">The target level, 1 to 5; in group mode, null for the automatic choice.</param>
/// <param name="SeparateParentContent">In hierarchy mode, whether the content directly under a heading above the target level is a chunk of its own.</param>
/// <param name="GlobalContext">In hierarchy mode, whether the first chunk's text is added to what is searched for every other chunk.</param>
/// <param name="GlobalContextTokens">How much of the first chunk is added, at most.</param>
/// <param name="MinimumMatches">The matches a rule set needs to be used.</param>
/// <param name="ForceRules">Whether the rule sets are used even when the parser gave headings.</param>
public sealed record TitleChunkerOptions(string Mode, int? Level, bool SeparateParentContent, bool GlobalContext, int GlobalContextTokens, int MinimumMatches, bool ForceRules)
{
    /// <summary>The hierarchy mode.</summary>
    public const string Hierarchy = "hierarchy";

    /// <summary>The group mode.</summary>
    public const string Group = "group";

    /// <summary>The schema of the settings, with those of the token chunker.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["hierarchy","group"],"default":"hierarchy"},
          "level":{"type":["integer","string"],"description":"1 to 5, or auto (group mode)"},
          "separateParentContent":{"type":"boolean","default":false},
          "globalContext":{"type":"boolean","default":false},
          "globalContextTokens":{"type":"integer","minimum":16,"maximum":2048,"default":256},
          "ruleSets":{"type":"array","items":{"type":"string","enum":["markdown","decimal","roman","structure"]}},
          "customRuleSets":{"type":"object","additionalProperties":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":5}},
          "minimumMatches":{"type":"integer","minimum":1,"default":3},
          "forceRules":{"type":"boolean","default":false},
          "childDelimiters":{"type":"string","description":"Splits each chunk into child chunks for search, the chunk itself shown"},
          "chunkSize":{"type":"integer","minimum":64,"maximum":8192,"default":1024},
          "overlapPercent":{"type":"integer","minimum":0,"maximum":50,"default":0},
          "delimiters":{"type":"string"},
          "tableContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0},
          "imageContextWindow":{"type":"integer","minimum":0,"maximum":2048,"default":0}
        }}
        """);

    /// <summary>Reads the settings and checks them.</summary>
    /// <exception cref="PermanentPortException">A setting has the wrong type or is out of its range.</exception>
    public static TitleChunkerOptions From(JsonElement? settings)
    {
        var given = settings is { ValueKind: JsonValueKind.Object } value ? value : default;
        bool Has(string name, out JsonElement found)
        {
            found = default;
            return given.ValueKind == JsonValueKind.Object && given.TryGetProperty(name, out found);
        }

        var mode = Has("mode", out var modeValue) ? modeValue.GetString() ?? Hierarchy : Hierarchy;
        if (mode is not (Hierarchy or Group))
        {
            throw new PermanentPortException($"The title chunker's mode is hierarchy or group, not '{mode}'.");
        }

        int? level = mode == Hierarchy ? 2 : null;
        if (Has("level", out var levelValue))
        {
            level = levelValue.ValueKind switch
            {
                JsonValueKind.Number when levelValue.TryGetInt32(out var number) && number is >= 1 and <= 5 => number,
                JsonValueKind.String when levelValue.GetString() == "auto" && mode == Group => null,
                _ => throw new PermanentPortException("The title chunker's level is 1 to 5, or auto in group mode."),
            };
        }

        bool Flag(string name) => Has(name, out var flag) && flag.ValueKind == JsonValueKind.True;
        int Number(string name, int fallback, int minimum, int maximum) =>
            !Has(name, out var number) ? fallback
            : number.TryGetInt32(out var parsed) && parsed >= minimum && parsed <= maximum ? parsed
            : throw new PermanentPortException($"The title chunker's {name} is {minimum} to {maximum}.");
        return new TitleChunkerOptions(mode, level, Flag("separateParentContent"), Flag("globalContext"), Number("globalContextTokens", 256, 16, 2048), Number("minimumMatches", 3, 1, 10_000), Flag("forceRules"));
    }
}

/// <summary>
/// The level of group mode when none is given (design document 05, section 8.2, step 4): the coarsest level whose sections,
/// each with what lies within it, have a median size within the token limit; the finest level of the document when none do.
/// </summary>
internal static class AutoLevelSelector
{
    /// <summary>The level, 1 or more; 1 for a document without headings.</summary>
    public static int Select(Section root, int limit, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(countTokens);
        var levels = root.Descendants.Select(section => section.Level).Distinct().Order().ToList();
        foreach (var level in levels)
        {
            var sizes = root.Descendants.Where(section => section.Level == level).Select(section => countTokens(string.Join('\n', section.All.Select(segment => segment.Text)))).Order().ToList();
            if (sizes[sizes.Count / 2] <= limit)
            {
                return level;
            }
        }

        return levels.Count == 0 ? 1 : levels[^1];
    }
}

/// <summary>
/// The title chunker (design document 05, section 8.2; FR-CHUNK-005 to 008): headings found as <see cref="HeadingDetector"/>
/// finds them, the tree of sections built, then chunks made by section. In hierarchy mode each section at the target level,
/// with what lies within it, is a chunk whose text starts with its heading path joined by <c> &gt; </c>, split by the token
/// chunker when it is larger than the limit, the path starting every part; the content directly under a heading above the
/// target level goes with the first chunk after it, or is a chunk of its own with <c>separateParentContent</c>; with
/// <c>globalContext</c>, the start of the first chunk is added to what is searched for every other. In group mode the
/// sections at the level (given or chosen) follow one another, adjacent ones under the same parent merged while they fit,
/// the path kept in the heading path only. Tables and figures are chunks of their own, as the token chunker makes them;
/// with <c>childDelimiters</c> every text chunk is split into child chunks for search.
/// </summary>
public sealed class TitleChunker : IChunker
{
    /// <summary>The target size of a chunk when the settings give none.</summary>
    public const int DefaultChunkSize = 1024;

    /// <inheritdoc />
    public ChunkerDescriptor Descriptor { get; } = new() { Id = "title", DisplayName = "Title chunker", OptionsSchema = TitleChunkerOptions.Schema };

    /// <inheritdoc />
    public IAsyncEnumerable<Chunk> ChunkAsync(ParsedDocument document, ChunkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        var title = TitleChunkerOptions.From(options.Settings);
        var token = TokenChunkerOptions.From(options.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("chunkSize", out _) ? options.Settings : WithChunkSize(options.Settings, DefaultChunkSize));
        var children = ChildSplitter.From(options.Settings);
        var (detected, _) = HeadingDetector.Detect(document, HeadingDetector.Sets(options.Settings), title.MinimumMatches, title.ForceRules);
        return Chunks(detected, options, title, token, children, cancellationToken).ToAsyncEnumerable();
    }

    private static JsonElement WithChunkSize(JsonElement? settings, int size)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (settings is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (var property in given.EnumerateObject())
            {
                values[property.Name] = property.Value.Clone();
            }
        }

        values["chunkSize"] = JsonSerializer.SerializeToElement(size);
        return JsonSerializer.SerializeToElement(values);
    }

    private static IEnumerable<Chunk> Chunks(ParsedDocument document, ChunkerOptions options, TitleChunkerOptions title, TokenChunkerOptions token, ChildSplitter? children, CancellationToken cancellationToken)
    {
        var count = options.CountTokens ?? ChunkText.Estimate;
        var limit = Math.Min(token.ChunkSize, options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit);
        var root = SectionTreeBuilder.Build(document);
        var groups = title.Mode == TitleChunkerOptions.Hierarchy ? HierarchyGroups(root, title.Level ?? 2, title.SeparateParentContent) : GroupGroups(root, title.Level ?? AutoLevelSelector.Select(root, limit, count), limit, count);
        var made = new List<(ChunkKind Kind, string Text, IReadOnlyList<Segment> From, IReadOnlyList<string> Path, string? IndexText, bool Split)>();
        foreach (var (all, path, prefix) in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var splitter = DelimiterSplitter.Parse(token.Delimiters);
            var heading = prefix ? string.Join(" > ", path) : null;

            // The path names the headings it holds, so the text does not repeat them; a margin keeps the path within the limit.
            IReadOnlyList<Segment> segments = heading is null ? all : [.. all.Where(segment => segment.BlockType != "heading" || !path.Contains(segment.Text, StringComparer.Ordinal))];
            if (segments.Count == 0)
            {
                // A section of nothing but its headings, such as an article written on one line, is its path.
                if (heading is not null && all.Count > 0)
                {
                    made.Add((ChunkKind.Text, heading, all, path, null, false));
                }

                continue;
            }

            var budget = Math.Max(TokenChunkerOptions.MinimumChunkSize / 2, limit - (heading is null ? 0 : count(heading) + 2));
            var pieces = TokenChunker.Pieces(segments, splitter, options.EmbeddingInputLimit ?? ChunkText.DefaultEmbeddingInputLimit, count);
            var assembler = new ChunkAssembler(token with { ChunkSize = budget }, count);

            // The headings the path stands for still give their places, to the first text chunk of the group.
            List<Segment> placed = [.. all.Where(segment => !segments.Contains(segment))];
            foreach (var assembled in assembler.Assemble(segments, pieces))
            {
                var text = assembled.Text.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                var from = assembled.Pieces.Select(piece => piece.Segment).Distinct().Select(index => segments[index]).ToList();
                if (assembled.Kind == ChunkKind.Text && placed.Count > 0)
                {
                    from = [.. placed, .. from];
                    placed = [];
                }

                var shown = heading is not null && assembled.Kind == ChunkKind.Text && !text.StartsWith(heading, StringComparison.Ordinal) ? heading + "\n" + text : text;
                made.Add((assembled.Kind, shown, from, path, assembled.IndexText, assembled.Pieces.Any(piece => piece.Split)));
            }
        }

        // The start of the first chunk, as the context of every other, in what is searched only.
        var context = title.GlobalContext && title.Mode == TitleChunkerOptions.Hierarchy && made.Count > 1 ? ChunkText.Prefix(made[0].Text, title.GlobalContextTokens, count) : null;
        var ordinal = 0;
        for (var index = 0; index < made.Count; index++)
        {
            var (kind, text, from, path, indexText, split) = made[index];
            var searched = context is not null && index > 0 ? context + "\n" + (indexText ?? text) : indexText;
            var chunk = ChunkText.Create(options.Document, kind, ordinal++, text, from, path, count(text), searched);
            if (split)
            {
                ChunkText.Warn(chunk, OversizeSplitter.Warning);
            }

            yield return chunk;
            if (children is not null && kind == ChunkKind.Text)
            {
                foreach (var child in children.Split(chunk, options.Document, () => ordinal++, count))
                {
                    yield return child;
                }
            }
        }
    }

    // Hierarchy mode: a group per section at the target level (or a deeper one whose parent lies above it), the content above
    // the level going with the next group or alone.
    private static IEnumerable<(IReadOnlyList<Segment> Segments, IReadOnlyList<string> Path, bool Prefix)> HierarchyGroups(Section root, int level, bool separate)
    {
        var pending = new List<Segment>();
        foreach (var group in Walk(root))
        {
            yield return group;
        }

        if (pending.Count > 0)
        {
            yield return (pending, [], false);
        }

        IEnumerable<(IReadOnlyList<Segment>, IReadOnlyList<string>, bool)> Walk(Section section)
        {
            if (section.Level >= level || (section.Level > 0 && section.Children.Count == 0))
            {
                IReadOnlyList<Segment> all = [.. pending, .. section.All];
                pending.Clear();
                yield return (all, section.Path, true);
                yield break;
            }

            var own = section.Own.ToList();
            if (own.Count > 0)
            {
                if (separate || section.Level == 0)
                {
                    yield return (own, section.Path, section.Level > 0);
                }
                else
                {
                    pending.AddRange(own);
                }
            }

            foreach (var child in section.Children)
            {
                foreach (var group in Walk(child))
                {
                    yield return group;
                }
            }
        }
    }

    // Group mode: the sections at the level, and the content above it, adjacent sections under one parent merged while they fit.
    private static List<(IReadOnlyList<Segment> Segments, IReadOnlyList<string> Path, bool Prefix)> GroupGroups(Section root, int level, int limit, Func<string, int> count)
    {
        var units = new List<(Section? Parent, IReadOnlyList<Segment> Segments, IReadOnlyList<string> Path)>();
        void Collect(Section section)
        {
            if (section.Level >= level || (section.Level > 0 && section.Children.Count == 0))
            {
                units.Add((section.Parent, [.. section.All], section.Path));
                return;
            }

            if (section.Own.Any())
            {
                units.Add((null, [.. section.Own], section.Path));
            }

            section.Children.ForEach(Collect);
        }

        Collect(root);
        var groups = new List<(IReadOnlyList<Segment>, IReadOnlyList<string>, bool)>();
        var current = new List<Segment>();
        IReadOnlyList<string> currentPath = [];
        Section? currentParent = null;
        var tokens = 0;
        foreach (var (parent, segments, path) in units)
        {
            var size = count(string.Join('\n', segments.Select(segment => segment.Text)));
            if (current.Count > 0 && (parent is null || parent != currentParent || tokens + size > limit))
            {
                groups.Add(([.. current], currentPath, false));
                current.Clear();
                tokens = 0;
            }

            if (current.Count == 0)
            {
                currentPath = path;
                currentParent = parent;
            }

            current.AddRange(segments);
            tokens += size;
        }

        if (current.Count > 0)
        {
            groups.Add(([.. current], currentPath, false));
        }

        return groups;
    }
}

/// <summary>
/// Parent and child chunks (design document 05, section 8.1, step 7; FR-CHUNK-005): with <c>childDelimiters</c> set, each
/// text chunk is split at them into <see cref="ChunkKind.Child"/> chunks that carry its id as their parent; the chunk is
/// kept for display and marked not searchable (the field <see cref="SearchableField"/> false), its children are embedded
/// and searched. A chunk the delimiters do not split has one child with its text.
/// </summary>
/// <param name="splitter">The child delimiters.</param>
public sealed class ChildSplitter(DelimiterSplitter splitter)
{
    /// <summary>The field that marks a chunk that is shown but not searched.</summary>
    public const string SearchableField = "searchable";

    /// <summary>The splitter of the settings' <c>childDelimiters</c>, or null when they set none.</summary>
    /// <exception cref="PermanentPortException">The delimiters are not valid.</exception>
    public static ChildSplitter? From(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } given || !given.TryGetProperty("childDelimiters", out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(value.GetString()))
        {
            return null;
        }

        return DelimiterSplitter.TryParse(value.GetString()!, out var parsed, out var error) ? new ChildSplitter(parsed!) : throw new PermanentPortException("The child delimiters are not valid: " + error);
    }

    /// <summary>The children of a chunk, which is marked not searchable; each takes the next ordinal.</summary>
    public IEnumerable<Chunk> Split(Chunk parent, PrismRag.SharedKernel.Ids.DocumentId document, Func<int> nextOrdinal, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(nextOrdinal);
        ArgumentNullException.ThrowIfNull(countTokens);
        parent.Fields[SearchableField] = false;
        var parts = splitter.Split(parent.Text).Select(part => part.Trim()).Where(part => part.Length > 0).ToList();
        if (parts.Count == 0)
        {
            parts = [parent.Text];
        }

        foreach (var part in parts)
        {
            var ordinal = nextOrdinal();
            var child = new Chunk
            {
                Id = ChunkIdFactory.Create(document, ChunkKind.Child, ordinal, part),
                Kind = ChunkKind.Child,
                Ordinal = ordinal,
                Text = part,
                ParentId = parent.Id,
                HeadingPath = parent.HeadingPath,
                Positions = parent.Positions,
                Pages = parent.Pages,
                TokenCount = countTokens(part),
            };
            child.Fields["blockTypes"] = parent.Fields.GetValueOrDefault("blockTypes");
            yield return child;
        }
    }
}

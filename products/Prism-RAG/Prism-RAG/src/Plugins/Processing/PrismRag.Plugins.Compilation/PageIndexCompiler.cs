using System.Globalization;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>
/// The page index of a document (design document 05, section 13.2; FR-KC-011): its sections, from the heading paths of
/// its chunks, summarised bottom-up, each a section's passages and the summaries of its sub-sections. Every section is an
/// artifact with its page range and the chunks beneath it, and a <c>tree_node</c> record; the document's root, a
/// <c>summary</c>.
/// </summary>
public sealed class PageIndexCompiler : IKnowledgeCompiler
{
    /// <summary>The title of the root, which stands for the whole document.</summary>
    public const string RootTitle = "Document";

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.page_index",
        DisplayName = "Page index",
        ArtifactKind = "page_index",
        Scope = CompilationScope.Document,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "maxDepth":{"type":"integer","minimum":1,"maximum":8,"default":6,"title":"Deepest heading level indexed"},
              "maxTokens":{"type":"integer","minimum":32,"maximum":2048,"default":200,"title":"Most tokens of a summary"},
              "prompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The section prompt, with {{ title }}, {{ passages }}, {{ words }} and {{ rules }}"},
              "globalRules":{"type":"string"}
            },"additionalProperties":false}
            """)),
    };

    /// <inheritdoc />
    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var chunks = await CompilerCalls.ChunksAsync(context, cancellationToken).ConfigureAwait(false);
        if (chunks.Count == 0)
        {
            return new CompilationOutcome(0);
        }

        var chat = CompilerCalls.Chat(context, "page index");
        var maxDepth = CompilerCalls.Number(context.Settings, "maxDepth", 6, 1, 8);
        var maxTokens = CompilerCalls.Number(context.Settings, "maxTokens", 200, 32, 2048);
        var prompt = CompilerCalls.Prompt(context.Settings, "prompt", SummaryPrompts.Section);

        // The sections, from the heading paths: a chunk belongs to the deepest section its path names.
        var root = new Section([], null);
        foreach (var chunk in chunks.OrderBy(chunk => chunk.Ordinal))
        {
            var section = root;
            foreach (var heading in chunk.HeadingPath.Take(maxDepth).Where(heading => heading.Trim().Length > 0))
            {
                section = section.Child(heading.Trim());
            }

            section.Chunks.Add(chunk);
        }

        var written = 0;
        foreach (var section in root.PostOrder())
        {
            var content = section.Chunks.Select(CompilerCalls.TextOf)
                .Concat(section.Children.Where(child => child.Summary.Length > 0).Select(child => $"{child.Title}: {child.Summary}"))
                .ToList();
            var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["title"] = section.Title,
                ["passages"] = CompilerCalls.Passages(content),
                ["words"] = (maxTokens * 3 / 4).ToString(CultureInfo.InvariantCulture),
            });
            section.Summary = CompilerCalls.Cut(await CompilerCalls.AskTextAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false), maxTokens);
            var below = section.AllChunks().ToList();
            var pages = below.SelectMany(chunk => chunk.Pages).ToList();
            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = section.Key,
                Title = section.Title,
                Body = section.Summary,
                SourceChunkIds = [.. below.Select(chunk => chunk.Id)],
                Fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [CompiledRecords.Field] = section.Parent is null ? "summary" : "tree_node",
                    ["summary"] = section.Summary,
                    ["path"] = string.Join(" > ", section.Path),
                    ["level"] = section.Path.Count.ToString(CultureInfo.InvariantCulture),
                    ["parent"] = section.Parent?.Key ?? string.Empty,
                    ["first_page"] = pages.Count == 0 ? string.Empty : pages.Min().ToString(CultureInfo.InvariantCulture),
                    ["last_page"] = pages.Count == 0 ? string.Empty : pages.Max().ToString(CultureInfo.InvariantCulture),
                },
            }, cancellationToken).ConfigureAwait(false);
            written++;
        }

        return new CompilationOutcome(written);
    }

    // A section of the document: its heading path, its own chunks and its sub-sections in the order they first appear.
    private sealed class Section(IReadOnlyList<string> path, Section? parent)
    {
        private readonly List<Section> _children = [];

        public IReadOnlyList<string> Path { get; } = path;

        public Section? Parent { get; } = parent;

        public IReadOnlyList<Section> Children => _children;

        public List<Chunk> Chunks { get; } = [];

        public string Summary { get; set; } = string.Empty;

        public string Title => Path.Count == 0 ? RootTitle : Path[^1];

        public string Key => Path.Count == 0 ? "section/" : "section/" + CompilerCalls.KeyOf(string.Join('\u001f', Path));

        public Section Child(string heading)
        {
            if (_children.Find(child => string.Equals(child.Title, heading, StringComparison.Ordinal)) is { } found)
            {
                return found;
            }

            var created = new Section([.. Path, heading], this);
            _children.Add(created);
            return created;
        }

        public IEnumerable<Chunk> AllChunks() => Chunks.Concat(_children.SelectMany(child => child.AllChunks())).OrderBy(chunk => chunk.Ordinal);

        public IEnumerable<Section> PostOrder() => _children.SelectMany(child => child.PostOrder()).Append(this);
    }
}

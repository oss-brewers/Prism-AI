using System.Globalization;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>The skills prompts (design document 05, section 13.2).</summary>
public static class SkillsPrompts
{
    /// <summary>The summary of a document from its first passages, as plain text.</summary>
    public const string Document = """
        Say in at most {{ words }} words what the document below is about and what a reader would find in it, in its language. Use only what its passages say.
        {{ rules }}
        Passages:
        {{ passages }}
        """;

    /// <summary>The summary of a directory from the summaries of what it holds, as plain text.</summary>
    public const string Directory = """
        Say in at most {{ words }} words what this directory of documents covers, from the summaries of what it holds below, so that a reader can decide whether to look inside. Start with a title of a few words on a line of its own.
        {{ rules }}
        Contents:
        {{ passages }}
        """;
}

/// <summary>
/// The skills directory of a dataset (design document 05, section 13.2; FR-KC-016): a navigable tree over its documents,
/// for an agent to descend from summaries to sources. Each changed document is summarised once and the summary kept; the
/// documents are grouped by the meaning of their summaries, with the dataset's embedding model, and the groups grouped
/// again up to a single root, each directory with a summary of what it holds. A leaf is a document, which names its page
/// index. The directory is built anew at every run from the documents' summaries, which the model is not asked for again.
/// </summary>
public sealed class SkillsCompiler : IKnowledgeCompiler
{
    /// <summary>The prefix of the keys of the documents' leaves.</summary>
    public const string DocumentPrefix = "skills/doc/";

    /// <summary>The key of the root directory.</summary>
    public const string RootKey = "skills/root";

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.skills",
        DisplayName = "Skills directory",
        ArtifactKind = "skills",
        Scope = CompilationScope.Dataset,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "threshold":{"type":"number","minimum":0,"maximum":1,"default":0.6,"title":"Grouping threshold"},
              "ratio":{"type":"number","minimum":0.05,"maximum":1,"default":0.3,"title":"Grouping ratio"},
              "maxDepth":{"type":"integer","minimum":1,"maximum":6,"default":3,"title":"Deepest directory level"},
              "maxTokens":{"type":"integer","minimum":32,"maximum":1024,"default":120,"title":"Most tokens of a summary"},
              "passages":{"type":"integer","minimum":1,"maximum":50,"default":8,"title":"Passages a document's summary reads"},
              "globalRules":{"type":"string"}
            },"additionalProperties":false}
            """)),
    };

    /// <inheritdoc />
    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Settings;
        var maxTokens = CompilerCalls.Number(settings, "maxTokens", 120, 32, 1024);
        var words = (maxTokens * 3 / 4).ToString(CultureInfo.InvariantCulture);
        var chunks = await CompilerCalls.ChunksAsync(context, cancellationToken).ConfigureAwait(false);
        var byDocument = chunks.GroupBy(chunk => chunk.Fields.GetValueOrDefault("document_id")?.ToString() ?? "unknown", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(chunk => chunk.Ordinal).ToList(), StringComparer.Ordinal);
        var plan = context.Plan;
        var changed = plan is null ? byDocument.Keys.ToHashSet(StringComparer.Ordinal) : plan.Changed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal);
        var removed = plan?.Removed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal) ?? [];

        var stored = new List<CompiledArtifact>();
        await foreach (var artifact in context.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false))
        {
            stored.Add(artifact);
        }

        // The documents: those stored, less the ones changed or removed, and those summarised now.
        var documents = new SortedDictionary<string, Leaf>(StringComparer.Ordinal);
        foreach (var artifact in stored.Where(artifact => artifact.Key.StartsWith(DocumentPrefix, StringComparison.Ordinal)))
        {
            var document = artifact.Key[DocumentPrefix.Length..];
            if (!changed.Contains(document) && !removed.Contains(document))
            {
                documents[document] = new Leaf(document, artifact.Title, artifact.Body, artifact.SourceChunkIds);
            }
        }

        var toRead = byDocument.Where(entry => changed.Contains(entry.Key)).ToList();
        var chat = toRead.Count > 0 || documents.Count > 0 ? CompilerCalls.Chat(context, "skills") : null;
        foreach (var (document, documentChunks) in toRead)
        {
            var passages = documentChunks.Take(CompilerCalls.Number(settings, "passages", 8, 1, 50)).Select(CompilerCalls.TextOf).ToList();
            var rendered = CompilerCalls.Render(SkillsPrompts.Document, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["words"] = words, ["passages"] = CompilerCalls.Passages(passages) });
            var summary = CompilerCalls.Cut(await CompilerCalls.AskTextAsync(context, chat!, rendered, cancellationToken).ConfigureAwait(false), maxTokens);
            var title = documentChunks.SelectMany(chunk => chunk.HeadingPath).FirstOrDefault(heading => heading.Trim().Length > 0)?.Trim() ?? Words(passages[0], 8);
            documents[document] = new Leaf(document, title, summary, [.. documentChunks.Select(chunk => chunk.Id)]);
        }

        if (documents.Count == 0)
        {
            foreach (var gone in stored)
            {
                await context.DeleteArtifactAsync(gone.Key, cancellationToken).ConfigureAwait(false);
            }

            return new CompilationOutcome(0);
        }

        // The directories: the documents grouped by meaning, level by level, up to one root.
        var leaves = documents.Values.ToList();
        var level = leaves.Select(leaf => new Node(DocumentPrefix + leaf.Document, leaf.Title, leaf.Summary, leaf.Sources, [])).ToList();
        var clusterer = new ThresholdClusterer(CompilerCalls.Fraction(settings, "threshold", 0.6, 0, 1), CompilerCalls.Fraction(settings, "ratio", 0.3, 0.05, 1));
        var maxDepth = CompilerCalls.Number(settings, "maxDepth", 3, 1, 6);
        var directories = new List<Node>();
        for (var depth = 1; level.Count > 1 && depth < maxDepth; depth++)
        {
            IReadOnlyList<IReadOnlyList<int>> groups = context.EmbeddingModel is { } embeddings
                ? clusterer.Cluster(await CompilerCalls.EmbedAsync(embeddings, [.. level.Select(node => node.Summary)], cancellationToken).ConfigureAwait(false))
                : [.. Enumerable.Range(0, level.Count).Chunk(Math.Max(2, (int)Math.Ceiling(1 / clusterer.Ratio)))];
            if (groups.Count >= level.Count)
            {
                break;
            }

            var next = new List<Node>();
            foreach (var group in groups)
            {
                var members = group.Select(index => level[index]).ToList();
                if (members.Count == 1)
                {
                    next.Add(members[0]);
                    continue;
                }

                var directory = await DirectoryAsync(context, chat!, members, words, maxTokens, "skills/dir/", cancellationToken).ConfigureAwait(false);
                directories.Add(directory);
                next.Add(directory);
            }

            level = next;
        }

        var root = await DirectoryAsync(context, chat!, level, words, maxTokens, RootKey, cancellationToken).ConfigureAwait(false);
        directories.Add(root);

        // Every node, the leaves naming their documents and page indexes; and the nodes no longer in the tree removed.
        var written = 0;
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var directory in directories)
        {
            foreach (var child in directory.Children)
            {
                child.Parent = directory.Key;
            }
        }

        foreach (var node in directories.Concat(Leaves(directories)))
        {
            var isLeaf = node.Key.StartsWith(DocumentPrefix, StringComparison.Ordinal);
            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["parent"] = node.Parent ?? string.Empty,
                ["children"] = string.Join(',', node.Children.Select(child => child.Key)),
            };
            if (isLeaf)
            {
                fields["document_id"] = node.Key[DocumentPrefix.Length..];
                fields["page_index"] = "section/";
            }

            await context.WriteArtifactAsync(new CompiledArtifact { Key = node.Key, Title = node.Title, Body = node.Summary, SourceChunkIds = node.Sources, Fields = fields }, cancellationToken).ConfigureAwait(false);
            keys.Add(node.Key);
            written++;
        }

        foreach (var gone in stored.Where(artifact => !keys.Contains(artifact.Key)))
        {
            await context.DeleteArtifactAsync(gone.Key, cancellationToken).ConfigureAwait(false);
        }

        return new CompilationOutcome(written);
    }

    private static IEnumerable<Node> Leaves(IEnumerable<Node> directories) =>
        directories.SelectMany(directory => directory.Children).Where(child => child.Key.StartsWith(DocumentPrefix, StringComparison.Ordinal)).DistinctBy(child => child.Key);

    private static async Task<Node> DirectoryAsync(CompilationContext context, Microsoft.Extensions.AI.IChatClient chat, IReadOnlyList<Node> members, string words, int maxTokens, string key, CancellationToken cancellationToken)
    {
        var rendered = CompilerCalls.Render(SkillsPrompts.Directory, context, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["words"] = words,
            ["passages"] = CompilerCalls.Passages(members.Select(member => $"{member.Title}: {member.Summary}")),
        });
        var answer = await CompilerCalls.AskTextAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
        var lines = answer.Split('\n', 2, StringSplitOptions.TrimEntries);
        var title = lines[0].Trim('#', ' ', '*');
        var summary = CompilerCalls.Cut(lines.Length > 1 && lines[1].Length > 0 ? lines[1] : answer, maxTokens);
        var sources = members.SelectMany(member => member.Sources).Distinct(StringComparer.Ordinal).ToList();
        var fullKey = key == RootKey ? RootKey : key + CompilerCalls.KeyOf(string.Join('|', members.Select(member => member.Key).Order(StringComparer.Ordinal)));
        return new Node(fullKey, title.Length == 0 ? "Directory" : Words(title, 12), summary, sources, members);
    }

    private static string Words(string text, int count) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(count));

    private sealed record Leaf(string Document, string Title, string Summary, IReadOnlyList<string> Sources);

    private sealed class Node(string key, string title, string summary, IReadOnlyList<string> sources, IReadOnlyList<Node> children)
    {
        public string Key { get; } = key;

        public string Title { get; } = title;

        public string Summary { get; } = summary;

        public IReadOnlyList<string> Sources { get; } = sources;

        public IReadOnlyList<Node> Children { get; } = children;

        public string? Parent { get; set; }
    }
}

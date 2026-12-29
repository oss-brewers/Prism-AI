using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>
/// The tree of summaries of a document (design document 05, section 13.2; FR-KC-010): its chunks grouped by meaning with
/// the <see cref="ThresholdClusterer"/>, each group summarised within the token limit, and the summaries grouped and
/// summarised again until one root or the maximum depth. Every node is an artifact citing the chunks beneath it, and a
/// searchable record: the root a <c>summary</c>, the others <c>tree_node</c>s. Optionally, each group of chunks gives its
/// atomic claims, each with a verbatim quote and its chunk, and its chunks joined as one leaf record (re-chunking by the
/// tree's leaves).
/// </summary>
public sealed class TreeCompiler : IKnowledgeCompiler
{
    /// <summary>The extraction template the claims run where the host gives extraction (C4.8).</summary>
    public const string ClaimsTemplate = "builtin/claims@1";

    /// <summary>The code of the warning for a claim whose quote is not in its passage.</summary>
    public const string UnsupportedClaimWarning = "compilation.claim-unsupported";

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.tree",
        DisplayName = "Tree of summaries",
        ArtifactKind = "tree",
        Scope = CompilationScope.Document,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "threshold":{"type":"number","minimum":0,"maximum":1,"default":0.75,"title":"Clustering threshold","description":"The similarity from which chunks or summaries are grouped"},
              "ratio":{"type":"number","minimum":0.05,"maximum":1,"default":0.3,"title":"Clustering ratio","description":"The most groups of a level as a share of the nodes beneath it"},
              "maxDepth":{"type":"integer","minimum":1,"maximum":8,"default":4,"title":"Maximum depth"},
              "maxTokens":{"type":"integer","minimum":32,"maximum":2048,"default":256,"title":"Most tokens of a summary"},
              "claims":{"type":"boolean","default":false,"title":"Extract claims","description":"Atomic statements with a verbatim quote and their chunk"},
              "rechunk":{"type":"boolean","default":false,"title":"Re-chunk by the leaves","description":"Each group of chunks is also searched as one passage"},
              "prompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The summary prompt, with {{ passages }}, {{ words }} and {{ rules }}"},
              "claimPrompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The claim prompt, with {{ passages }} and {{ rules }}"},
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

        var chat = CompilerCalls.Chat(context, "tree");
        var embeddings = context.EmbeddingModel ?? throw new InvalidOperationException("The tree compiler groups chunks by meaning and needs the dataset's embedding model, which could not be reached.");
        var settings = context.Settings;
        var clusterer = new ThresholdClusterer(CompilerCalls.Fraction(settings, "threshold", 0.75, 0, 1), CompilerCalls.Fraction(settings, "ratio", 0.3, 0.05, 1));
        var maxDepth = CompilerCalls.Number(settings, "maxDepth", 4, 1, 8);
        var maxTokens = CompilerCalls.Number(settings, "maxTokens", 256, 32, 2048);
        var prompt = CompilerCalls.Prompt(settings, "prompt", SummaryPrompts.Group);
        var warnings = new List<StageWarning>();

        var texts = chunks.Select(CompilerCalls.TextOf).ToList();
        var vectors = await CompilerCalls.EmbedAsync(embeddings, texts, cancellationToken).ConfigureAwait(false);
        var level = chunks.Select((chunk, index) => new Node(0, texts[index], [chunk.Id], [], null) { Vector = vectors[index] }).ToList();
        var built = new List<Node>();
        var leafGroups = new List<IReadOnlyList<Node>>();
        for (var depth = 1; depth <= maxDepth && (level.Count > 1 || depth == 1); depth++)
        {
            var groups = clusterer.Cluster([.. level.Select(node => node.Vector)]);
            if (groups.Count == level.Count && level.Count > 1)
            {
                // Nothing was grouped: the level is summarised as one, so that the tree ends in a root.
                groups = [[.. Enumerable.Range(0, level.Count)]];
            }

            var next = new List<Node>();
            foreach (var group in groups)
            {
                var members = group.Select(index => level[index]).ToList();
                var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["passages"] = CompilerCalls.Passages(members.Select(member => member.Text)),
                    ["words"] = (maxTokens * 3 / 4).ToString(CultureInfo.InvariantCulture),
                });
                var summary = CompilerCalls.Cut(await CompilerCalls.AskTextAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false), maxTokens);
                var node = new Node(depth, summary, [.. members.SelectMany(member => member.Sources)], members, null);
                foreach (var member in members)
                {
                    member.Parent = node;
                }

                next.Add(node);
                if (depth == 1)
                {
                    leafGroups.Add(members);
                }
            }

            var summaries = await CompilerCalls.EmbedAsync(embeddings, [.. next.Select(node => node.Text)], cancellationToken).ConfigureAwait(false);
            for (var index = 0; index < next.Count; index++)
            {
                next[index].Vector = summaries[index];
            }

            built.AddRange(next);
            level = next;
        }

        var order = chunks.Select((chunk, index) => (chunk.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
        var written = 0;
        foreach (var node in built)
        {
            var root = node.Parent is null && level.Count == 1;
            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = node.Key,
                Title = Title(node.Level, node.Text),
                Body = node.Text,
                SourceChunkIds = [.. node.Sources.OrderBy(id => order[id])],
                Fields = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [CompiledRecords.Field] = root ? "summary" : "tree_node",
                    ["summary"] = node.Text,
                    ["level"] = node.Level.ToString(CultureInfo.InvariantCulture),
                    ["parent"] = node.Parent?.Key ?? string.Empty,
                    ["children"] = string.Join(',', node.Children.Where(child => child.Level > 0).Select(child => child.Key)),
                },
            }, cancellationToken).ConfigureAwait(false);
            written++;
        }

        if (CompilerCalls.Flag(settings, "rechunk"))
        {
            foreach (var group in leafGroups)
            {
                var sources = group.SelectMany(leaf => leaf.Sources).OrderBy(id => order[id]).ToList();
                var text = string.Join("\n\n", sources.Select(id => texts[order[id]]));
                await context.WriteArtifactAsync(new CompiledArtifact
                {
                    Key = "leaf/" + CompilerCalls.KeyOf(string.Join('|', sources)),
                    Title = Title(0, text),
                    Body = text,
                    SourceChunkIds = sources,
                    Fields = new Dictionary<string, string>(StringComparer.Ordinal) { [CompiledRecords.Field] = "tree_node", ["leaf"] = "true", ["level"] = "0" },
                }, cancellationToken).ConfigureAwait(false);
                written++;
            }
        }

        if (CompilerCalls.Flag(settings, "claims"))
        {
            var claimPrompt = CompilerCalls.Prompt(settings, "claimPrompt", ClaimPrompts.Claims);

            // A prompt of the dataset's own wins over the extraction template, which runs where the host gives one (C4.8).
            var extraction = CompilerCalls.Text(settings, "claimPrompt") is null ? context.Extraction : null;
            foreach (var group in leafGroups)
            {
                var proposed = extraction is null
                    ? await AskClaimsAsync(context, chat, claimPrompt, group, cancellationToken).ConfigureAwait(false)
                    : await ExtractClaimsAsync(context, extraction, [.. group.Select(leaf => chunks[order[leaf.Sources[0]]])], cancellationToken).ConfigureAwait(false);
                written += await ClaimsAsync(context, proposed, group, warnings, cancellationToken).ConfigureAwait(false);
            }
        }

        return new CompilationOutcome(written, 0, warnings);
    }

    // A claim as the model proposed it: the passages (by position in the group) it may rest on.
    private sealed record Proposed(string Statement, string Quote, IReadOnlyList<int> Passages);

    // The claims of one group through the compiler's prompt; null when the answer holds no list of claims.
    private static async Task<IReadOnlyList<Proposed>?> AskClaimsAsync(CompilationContext context, Microsoft.Extensions.AI.IChatClient chat, string prompt, IReadOnlyList<Node> group, CancellationToken cancellationToken)
    {
        var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["passages"] = CompilerCalls.Passages(group.Select(leaf => leaf.Text)) });
        var answer = await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
        if (answer is not { } json || !json.TryGetProperty("claims", out var claims) || claims.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return [.. claims.EnumerateArray().Select(claim =>
        {
            var passage = claim.ValueKind == JsonValueKind.Object && claim.TryGetProperty("passage", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var number) ? number : 0;
            return new Proposed(Text(claim, "statement"), Text(claim, "quote"), passage >= 1 && passage <= group.Count ? [passage - 1] : []);
        })];
    }

    // The claims of one group through builtin/claims@1: each claim may rest on the chunks the run names as its sources.
    private static async Task<IReadOnlyList<Proposed>?> ExtractClaimsAsync(CompilationContext context, ICompilerExtraction extraction, IReadOnlyList<Chunk> group, CancellationToken cancellationToken)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["rules"] = CompilerCalls.Text(context.Settings, "globalRules") ?? string.Empty };
        if (await extraction.ExtractAsync(ClaimsTemplate, group, values, null, cancellationToken).ConfigureAwait(false) is not { } items)
        {
            return null;
        }

        var position = group.Select((chunk, index) => (chunk.Id, index)).ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
        return [.. items.Select(item => new Proposed(Text(item.Value, "statement"), Text(item.Value, "quote"),
            [.. item.Sources.Where(position.ContainsKey).Select(id => position[id])]))];
    }

    // Writes the claims of one group: a claim whose quote is not word for word in a passage it may rest on is dropped with a warning.
    private static async Task<int> ClaimsAsync(CompilationContext context, IReadOnlyList<Proposed>? proposed, IReadOnlyList<Node> group, List<StageWarning> warnings, CancellationToken cancellationToken)
    {
        if (proposed is null)
        {
            warnings.Add(new StageWarning(CompilerCalls.MalformedWarning, "The model gave no list of claims for a group of passages."));
            return 0;
        }

        var written = 0;
        foreach (var claim in proposed)
        {
            var passage = claim.Statement.Length == 0 || claim.Quote.Length == 0
                ? -1
                : claim.Passages.FirstOrDefault(index => Normalised(group[index].Text).Contains(Normalised(claim.Quote), StringComparison.Ordinal), -1);
            if (passage < 0)
            {
                warnings.Add(new StageWarning(UnsupportedClaimWarning, $"A claim was dropped: its quote is not word for word in the passage it names ({Truncate(claim.Statement)})."));
                continue;
            }

            var chunk = group[passage].Sources[0];
            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = "claim/" + CompilerCalls.KeyOf(chunk + "|" + claim.Statement),
                Title = Truncate(claim.Statement),
                Body = claim.Statement,
                SourceChunkIds = [chunk],
                Fields = new Dictionary<string, string>(StringComparer.Ordinal) { [CompiledRecords.Field] = "claim", ["quote"] = claim.Quote, ["chunk_id"] = chunk },
            }, cancellationToken).ConfigureAwait(false);
            written++;
        }

        return written;
    }

    private static string Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    private static string Normalised(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200];

    private static string Title(int level, string text)
    {
        var first = text.Split('\n', 2)[0].Trim();
        var title = first.Length <= 80 ? first : first[..80].TrimEnd() + "…";
        return level == 0 ? title : string.Create(CultureInfo.InvariantCulture, $"Level {level}: {title}");
    }

    // A node of the tree: a chunk at level 0, a summary above it. Its key depends only on its level and the chunks beneath it.
    private sealed class Node(int level, string text, IReadOnlyList<string> sources, IReadOnlyList<Node> children, Node? parent)
    {
        public int Level { get; } = level;

        public string Text { get; } = text;

        public IReadOnlyList<string> Sources { get; } = sources;

        public IReadOnlyList<Node> Children { get; } = children;

        public Node? Parent { get; set; } = parent;

        public float[] Vector { get; set; } = [];

        public string Key => string.Create(CultureInfo.InvariantCulture, $"tree/{Level}/{CompilerCalls.KeyOf(string.Join('|', Sources.Order(StringComparer.Ordinal)))}");
    }
}

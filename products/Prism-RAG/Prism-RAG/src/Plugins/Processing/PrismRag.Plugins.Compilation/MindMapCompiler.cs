using System.Globalization;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>
/// The mind map of a document (design document 05, section 13.2; FR-KC-012). Map: the topics and sub-topics of each
/// section's passages, a section being the chunks under one top-level heading, a few at a time. Reduce: one hierarchy
/// under a single root the model names, topics merged when their labels are the same once normalised or, with the
/// dataset's embedding model, when they mean the same, and cut at the maximum depth. The map is one artifact, its body
/// the hierarchy as JSON with each topic's chunks.
/// </summary>
public sealed class MindMapCompiler : IKnowledgeCompiler
{
    /// <summary>The key of the map: a document has one.</summary>
    public const string Key = "mind_map";

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.mind_map",
        DisplayName = "Mind map",
        ArtifactKind = "mind_map",
        Scope = CompilationScope.Document,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","properties":{
              "maxDepth":{"type":"integer","minimum":2,"maximum":6,"default":3,"title":"Maximum depth","description":"The levels of the map, the root included"},
              "similarity":{"type":"number","minimum":0.5,"maximum":1,"default":0.9,"title":"Merge similarity","description":"The similarity from which two topics are one"},
              "batch":{"type":"integer","minimum":1,"maximum":100,"default":20,"title":"Chunks per call"},
              "prompt":{"type":"string","maxLength":{{{CompilerCalls.MaximumPromptLength}}},"description":"The topic prompt, with {{ passages }} and {{ rules }}"},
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

        var chat = CompilerCalls.Chat(context, "mind map");
        var maxDepth = CompilerCalls.Number(context.Settings, "maxDepth", 3, 2, 6);
        var similarity = CompilerCalls.Fraction(context.Settings, "similarity", 0.9, 0.5, 1);
        var batch = CompilerCalls.Number(context.Settings, "batch", 20, 1, 100);
        var prompt = CompilerCalls.Prompt(context.Settings, "prompt", MindMapPrompts.Topics);
        var warnings = new List<StageWarning>();

        // Map: the topics of each section's passages, a batch at a time.
        var topics = new List<Topic>();
        var sections = chunks.OrderBy(chunk => chunk.Ordinal).GroupBy(chunk => chunk.HeadingPath.Count > 0 ? chunk.HeadingPath[0] : string.Empty, StringComparer.Ordinal);
        foreach (var section in sections)
        {
            foreach (var part in section.Chunk(batch))
            {
                var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["passages"] = CompilerCalls.Passages(part.Select(CompilerCalls.TextOf)) });
                var answer = await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
                if (answer is not { } json || !json.TryGetProperty("topics", out var found) || found.ValueKind != JsonValueKind.Array)
                {
                    warnings.Add(new StageWarning(CompilerCalls.MalformedWarning, "The model gave no topics for a group of passages."));
                    continue;
                }

                topics.AddRange(Read(found, [.. part.Select(chunk => chunk.Id)]));
            }
        }

        // Reduce: one hierarchy, its duplicates merged, its depth cut, under the root the model names.
        topics = Merge(topics);
        if (context.EmbeddingModel is { } embeddings)
        {
            topics = await MergeByMeaningAsync(topics, embeddings, similarity, cancellationToken).ConfigureAwait(false);
        }

        var rootPrompt = CompilerCalls.Render(MindMapPrompts.Root, context, new Dictionary<string, string>(StringComparer.Ordinal) { ["passages"] = string.Join('\n', topics.Select(topic => "- " + topic.Label)) });
        var label = topics.Count == 0 ? string.Empty : (await CompilerCalls.AskTextAsync(context, chat, rootPrompt, cancellationToken).ConfigureAwait(false)).Split('\n')[0].Trim().Trim('"');
        var root = new Topic(label.Length == 0 ? "Document" : CompilerCalls.Cut(label, 30), [.. chunks.Select(chunk => chunk.Id)]) { Children = topics };
        Trim(root, 1, maxDepth);
        await context.WriteArtifactAsync(new CompiledArtifact
        {
            Key = Key,
            Title = root.Label,
            Body = JsonSerializer.Serialize(Shape(root)),
            SourceChunkIds = [.. chunks.OrderBy(chunk => chunk.Ordinal).Select(chunk => chunk.Id)],
            Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["topics"] = Count(root).ToString(CultureInfo.InvariantCulture) },
        }, cancellationToken).ConfigureAwait(false);
        return new CompilationOutcome(1, 0, warnings);
    }

    /// <summary>A label as topics are compared: upper case, letters and digits, single spaces.</summary>
    public static string Normalise(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        var text = new StringBuilder(label.Length);
        foreach (var character in label.ToUpperInvariant())
        {
            text.Append(char.IsLetterOrDigit(character) ? character : ' ');
        }

        return string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static List<Topic> Read(JsonElement topics, IReadOnlyList<string> sources)
    {
        var read = new List<Topic>();
        foreach (var item in topics.EnumerateArray())
        {
            var label = item.ValueKind switch
            {
                JsonValueKind.String => item.GetString(),
                JsonValueKind.Object when item.TryGetProperty("label", out var named) && named.ValueKind == JsonValueKind.String => named.GetString(),
                _ => null,
            };
            if (label?.Trim() is not { Length: > 0 } trimmed)
            {
                continue;
            }

            var topic = new Topic(CompilerCalls.Cut(trimmed, 30), sources);
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("subtopics", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                topic.Children = Read(children, sources);
            }

            read.Add(topic);
        }

        return read;
    }

    // Topics with the same label once normalised are one: their chunks and sub-topics together, the first label kept.
    private static List<Topic> Merge(List<Topic> topics)
    {
        var merged = new List<Topic>();
        foreach (var topic in topics)
        {
            if (merged.Find(other => Normalise(other.Label) == Normalise(topic.Label)) is { } same)
            {
                same.Absorb(topic);
            }
            else
            {
                merged.Add(topic);
            }
        }

        foreach (var topic in merged)
        {
            topic.Children = Merge(topic.Children);
        }

        return merged;
    }

    private static async Task<List<Topic>> MergeByMeaningAsync(List<Topic> topics, Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>> embeddings, double similarity, CancellationToken cancellationToken)
    {
        if (topics.Count > 1)
        {
            var vectors = await CompilerCalls.EmbedAsync(embeddings, [.. topics.Select(topic => topic.Label)], cancellationToken).ConfigureAwait(false);
            var kept = new List<(Topic Topic, float[] Vector)>();
            for (var index = 0; index < topics.Count; index++)
            {
                if (kept.FirstOrDefault(other => ThresholdClusterer.Cosine(other.Vector, vectors[index]) >= similarity) is { Topic: { } same })
                {
                    same.Absorb(topics[index]);
                }
                else
                {
                    kept.Add((topics[index], vectors[index]));
                }
            }

            topics = [.. kept.Select(entry => entry.Topic)];
        }

        foreach (var topic in topics)
        {
            topic.Children = Merge(await MergeByMeaningAsync(topic.Children, embeddings, similarity, cancellationToken).ConfigureAwait(false));
        }

        return topics;
    }

    private static void Trim(Topic topic, int depth, int maxDepth)
    {
        if (depth >= maxDepth)
        {
            topic.Children = [];
            return;
        }

        foreach (var child in topic.Children)
        {
            Trim(child, depth + 1, maxDepth);
        }
    }

    private static int Count(Topic topic) => 1 + topic.Children.Sum(Count);

    private static object Shape(Topic topic) => new
    {
        label = topic.Label,
        sources = topic.Sources,
        children = topic.Children.Select(Shape).ToList(),
    };

    // A topic of the map, with the chunks it was found in.
    private sealed class Topic(string label, IReadOnlyList<string> sources)
    {
        public string Label { get; } = label;

        public IReadOnlyList<string> Sources { get; private set; } = sources;

        public List<Topic> Children { get; set; } = [];

        public void Absorb(Topic other)
        {
            Sources = [.. Sources.Union(other.Sources, StringComparer.Ordinal)];
            Children.AddRange(other.Children);
        }
    }
}

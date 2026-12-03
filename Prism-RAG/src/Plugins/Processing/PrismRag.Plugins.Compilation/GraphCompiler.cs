using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Compilation;

/// <summary>The graph prompt (design document 05, section 13.2).</summary>
public static class GraphPrompts
{
    /// <summary>The entities and relations of the numbered passages under the specifications, as JSON.</summary>
    public const string Extract = """
        Extract the entities and the relations between them that the numbered passages below state.
        Entity types:
        {{ entities }}
        Relation types:
        {{ relations }}
        Use only these types. Give each entity's name as the passage writes it, what the passage says of it, and the passage's number; each relation by the names of its two entities.
        {{ rules }}
        Answer with only a JSON object such as {"entities": [{"name": "Ada Lovelace", "type": "person", "description": "A mathematician.", "passage": 1}], "relations": [{"from": "Ada Lovelace", "to": "Analytical Engine", "type": "wrote_about", "description": "She wrote the first program for it.", "passage": 1}]}.

        Passages:
        {{ passages }}
        """;
}

/// <summary>
/// The graph of a dataset (design document 05, section 13.2; FR-KC-013). Map: the entities and relations each changed
/// document's chunks state under the entity and relation specifications, kept as the document's contribution. Resolve: the
/// mentions of all documents' contributions merged by the <see cref="EntityResolver"/>, by normalised name and type and,
/// with the dataset's embedding model, by meaning. Each entity is an artifact citing its chunks, each relation an edge
/// between two of them; a relation to an entity that is not one is dropped with a warning. The dataset's graph is merged
/// incrementally: a document compiled again replaces its contribution, a removed one takes its contribution away, and an
/// entity no contribution names any more is deleted.
/// </summary>
public sealed class GraphCompiler : IKnowledgeCompiler
{
    /// <summary>The code of the warning for a relation whose end is not an entity.</summary>
    public const string UnresolvedRelationWarning = "compilation.relation-unresolved";

    /// <summary>The prefix of the keys of the documents' contributions.</summary>
    public const string ContributionPrefix = "contribution/";

    /// <summary>The entity types used when the template sets none.</summary>
    public static IReadOnlyList<string> DefaultEntityTypes { get; } = ["person", "organisation", "place", "event", "product", "concept"];

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <inheritdoc />
    public CompilerDescriptor Descriptor { get; } = new()
    {
        Id = "compilation.graph",
        DisplayName = "Knowledge graph",
        ArtifactKind = "graph",
        Scope = CompilationScope.Dataset,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$$"""
            {"type":"object","properties":{
              "entityTypes":{"type":"array","title":"Entity specification","items":{"type":"object","properties":{"name":{"type":"string"},"description":{"type":"string"},"examples":{"type":"array","items":{"type":"string"}}},"required":["name"]}},
              "relationTypes":{"type":"array","title":"Relation specification","items":{"type":"object","properties":{"name":{"type":"string"},"description":{"type":"string"},"examples":{"type":"array","items":{"type":"string"}}},"required":["name"]}},
              "similarity":{"type":"number","minimum":0.5,"maximum":1,"default":0.92,"title":"Merge similarity","description":"The similarity of names from which two entities of a type are one"},
              "batch":{"type":"integer","minimum":1,"maximum":100,"default":10,"title":"Chunks per call"},
              "prompt":{"type":"string","maxLength":{{{{CompilerCalls.MaximumPromptLength}}}},"description":"The extraction prompt, with {{ entities }}, {{ relations }}, {{ passages }} and {{ rules }}"},
              "globalRules":{"type":"string"}
            },"additionalProperties":false}
            """)),
    };

    /// <inheritdoc />
    public async Task<CompilationOutcome> CompileAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var warnings = new List<StageWarning>();
        var entityTypes = Types(context.Settings, "entityTypes", DefaultEntityTypes);
        var relationTypes = Types(context.Settings, "relationTypes", []);
        var chunks = await CompilerCalls.ChunksAsync(context, cancellationToken).ConfigureAwait(false);
        var byDocument = chunks.GroupBy(DocumentOf, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.OrderBy(chunk => chunk.Ordinal).ToList(), StringComparer.Ordinal);
        var plan = context.Plan;
        var changed = plan is null ? byDocument.Keys.ToHashSet(StringComparer.Ordinal) : plan.Changed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal);
        var removed = plan?.Removed.Select(document => document.ToString()).ToHashSet(StringComparer.Ordinal) ?? [];

        // The contributions stored, less those of the documents compiled again or removed.
        var stored = new List<CompiledArtifact>();
        await foreach (var artifact in context.ReadArtifactsAsync(cancellationToken).ConfigureAwait(false))
        {
            stored.Add(artifact);
        }

        var contributions = new SortedDictionary<string, Contribution>(StringComparer.Ordinal);
        foreach (var artifact in stored.Where(artifact => artifact.Key.StartsWith(ContributionPrefix, StringComparison.Ordinal)))
        {
            var document = artifact.Key[ContributionPrefix.Length..];
            if (!changed.Contains(document) && !removed.Contains(document) && JsonSerializer.Deserialize<Contribution>(artifact.Body, _json) is { } contribution)
            {
                contributions[document] = contribution;
            }
        }

        // Map: the contributions of the documents compiled now.
        var written = 0;
        if (changed.Count > 0 && byDocument.Count > 0)
        {
            var chat = CompilerCalls.Chat(context, "graph");
            var batch = CompilerCalls.Number(context.Settings, "batch", 10, 1, 100);
            var prompt = CompilerCalls.Prompt(context.Settings, "prompt", GraphPrompts.Extract);
            foreach (var (document, documentChunks) in byDocument.Where(entry => changed.Contains(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                var contribution = await ExtractAsync(context, chat, prompt, documentChunks, batch, entityTypes, relationTypes, warnings, cancellationToken).ConfigureAwait(false);
                contributions[document] = contribution;
                await context.WriteArtifactAsync(new CompiledArtifact
                {
                    Key = ContributionPrefix + document,
                    Title = "Graph contribution of a document",
                    Body = JsonSerializer.Serialize(contribution, _json),
                    SourceChunkIds = [.. documentChunks.Select(chunk => chunk.Id)],
                    Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["document_id"] = document },
                }, cancellationToken).ConfigureAwait(false);
                written++;
            }
        }

        foreach (var document in removed)
        {
            await context.DeleteArtifactAsync(ContributionPrefix + document, cancellationToken).ConfigureAwait(false);
        }

        // Resolve: one entity of each set of mentions, across every document's contribution.
        var resolver = new EntityResolver(CompilerCalls.Fraction(context.Settings, "similarity", 0.92, 0.5, 1));
        var mentions = contributions.Values.SelectMany(contribution => contribution.Entities).Select(entity => new ExtractedEntity(entity.Name, entity.Type, entity.Description ?? string.Empty, entity.Sources)).ToList();
        var entities = await resolver.ResolveAsync(mentions, context.EmbeddingModel, cancellationToken).ConfigureAwait(false);
        foreach (var entity in entities)
        {
            await context.WriteArtifactAsync(new CompiledArtifact
            {
                Key = entity.Key,
                Title = entity.Name,
                Body = entity.Description.Length > 0 ? entity.Description : entity.Name,
                SourceChunkIds = entity.Sources,
                Fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = entity.Type, ["aliases"] = string.Join("; ", entity.Aliases) },
            }, cancellationToken).ConfigureAwait(false);
            written++;
        }

        // An entity no contribution names any more goes.
        var current = entities.Select(entity => entity.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in stored.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal) && !current.Contains(artifact.Key)))
        {
            await context.DeleteArtifactAsync(gone.Key, cancellationToken).ConfigureAwait(false);
        }

        // The relations between resolved entities, each once with the chunks of every mention of it.
        var byAlias = new Dictionary<string, ResolvedEntity>(StringComparer.Ordinal);
        foreach (var entity in entities)
        {
            foreach (var alias in entity.Aliases)
            {
                byAlias.TryAdd(EntityResolver.Normalise(alias), entity);
            }
        }

        var edges = new Dictionary<(string From, string To, string Relation), (int Count, List<string> Sources)>();
        foreach (var relation in contributions.Values.SelectMany(contribution => contribution.Relations))
        {
            if (!byAlias.TryGetValue(EntityResolver.Normalise(relation.From), out var from) || !byAlias.TryGetValue(EntityResolver.Normalise(relation.To), out var to))
            {
                warnings.Add(new StageWarning(UnresolvedRelationWarning, $"A relation was dropped: \"{relation.From}\" {relation.Type} \"{relation.To}\" names an entity that was not found."));
                continue;
            }

            var key = (from.Key, to.Key, relation.Type);
            var (count, sources) = edges.TryGetValue(key, out var found) ? found : (0, new List<string>());
            sources.AddRange(relation.Sources.Where(source => !sources.Contains(source)));
            edges[key] = (count + 1, sources);
        }

        foreach (var ((from, to, type), (count, sources)) in edges.OrderBy(edge => edge.Key.From, StringComparer.Ordinal).ThenBy(edge => edge.Key.To, StringComparer.Ordinal).ThenBy(edge => edge.Key.Relation, StringComparer.Ordinal))
        {
            await context.WriteEdgeAsync(new CompiledEdge { From = from, To = to, Relation = type, Weight = count, SourceChunkIds = sources }, cancellationToken).ConfigureAwait(false);
        }

        return new CompilationOutcome(written, 0, warnings);
    }

    private static string DocumentOf(Chunk chunk) =>
        chunk.Fields.GetValueOrDefault("document_id")?.ToString() is { Length: > 0 } document ? document : "unknown";

    // The types of a specification: their names, with their descriptions and examples for the prompt.
    private static IReadOnlyList<string> Types(JsonElement? settings, string name, IReadOnlyList<string> fallback)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } given || !given.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return fallback;
        }

        var types = list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String)
            .Select(item =>
            {
                var line = item.GetProperty("name").GetString()!.Trim();
                if (item.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String)
                {
                    line += ": " + description.GetString();
                }

                if (item.TryGetProperty("examples", out var examples) && examples.ValueKind == JsonValueKind.Array)
                {
                    line += " (for example " + string.Join(", ", examples.EnumerateArray().Where(example => example.ValueKind == JsonValueKind.String).Select(example => example.GetString())) + ")";
                }

                return line;
            })
            .Where(line => line.Length > 0)
            .ToList();
        return types.Count == 0 ? fallback : types;
    }

    private static string TypeName(string line) => line.Split(':', 2)[0].Split(" (", 2)[0].Trim();

    private static async Task<Contribution> ExtractAsync(CompilationContext context, Microsoft.Extensions.AI.IChatClient chat, string prompt, List<Chunk> chunks, int batch, IReadOnlyList<string> entityTypes, IReadOnlyList<string> relationTypes, List<StageWarning> warnings, CancellationToken cancellationToken)
    {
        var allowedEntities = entityTypes.Select(TypeName).ToDictionary(type => EntityResolver.Normalise(type), type => type, StringComparer.Ordinal);
        var allowedRelations = relationTypes.Select(TypeName).ToDictionary(type => EntityResolver.Normalise(type), type => type, StringComparer.Ordinal);
        var entities = new List<ContributedEntity>();
        var relations = new List<ContributedRelation>();
        foreach (var part in chunks.Chunk(batch))
        {
            var rendered = CompilerCalls.Render(prompt, context, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["entities"] = string.Join('\n', entityTypes.Select(type => "- " + type)),
                ["relations"] = relationTypes.Count == 0 ? "- any relation the passages state, named in a few words joined by underscores" : string.Join('\n', relationTypes.Select(type => "- " + type)),
                ["passages"] = CompilerCalls.Passages(part.Select(CompilerCalls.TextOf)),
            });
            var answer = await CompilerCalls.AskJsonAsync(context, chat, rendered, cancellationToken).ConfigureAwait(false);
            if (answer is not { } json)
            {
                warnings.Add(new StageWarning(CompilerCalls.MalformedWarning, "The model gave no entities for a group of passages."));
                continue;
            }

            foreach (var item in Items(json, "entities"))
            {
                if (Passage(item, part) is { } chunk && Text(item, "name") is { Length: > 0 } entityName
                    && allowedEntities.TryGetValue(EntityResolver.Normalise(Text(item, "type")), out var type))
                {
                    entities.Add(new ContributedEntity(entityName, type, Text(item, "description"), [chunk]));
                }
            }

            foreach (var item in Items(json, "relations"))
            {
                var relation = Text(item, "type");
                var known = allowedRelations.Count == 0 ? relation.Trim().Replace(' ', '_') : allowedRelations.GetValueOrDefault(EntityResolver.Normalise(relation));
                if (Passage(item, part) is { } chunk && known is { Length: > 0 } && Text(item, "from") is { Length: > 0 } from && Text(item, "to") is { Length: > 0 } to)
                {
                    relations.Add(new ContributedRelation(from, to, known, Text(item, "description"), [chunk]));
                }
            }
        }

        return new Contribution(entities, relations);
    }

    private static IEnumerable<JsonElement> Items(JsonElement json, string name) =>
        json.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object) : [];

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : string.Empty;

    private static string? Passage(JsonElement item, Chunk[] part) =>
        item.TryGetProperty("passage", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= 1 && number <= part.Length ? part[number - 1].Id : null;

    /// <summary>A document's contribution to the graph, kept as its own artifact.</summary>
    internal sealed record Contribution(IReadOnlyList<ContributedEntity> Entities, IReadOnlyList<ContributedRelation> Relations);

    /// <summary>An entity a document mentions.</summary>
    internal sealed record ContributedEntity(string Name, string Type, string? Description, IReadOnlyList<string> Sources);

    /// <summary>A relation a document states.</summary>
    internal sealed record ContributedRelation(string From, string To, string Type, string? Description, IReadOnlyList<string> Sources);
}

using System.Text;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// The reads of compiled artifacts for retrieval and the agentic tools (<see cref="INavigationService"/>): documents routed
/// by their page index and tree, a document's outline and claims, the section around a chunk, and the graph's neighbours.
/// A query matches by its words: the share of them a structure holds, case and punctuation aside. Only the datasets the
/// caller may read are read.
/// </summary>
internal sealed class NavigationService(CompilationDbContext context, IDatasetCatalog datasets, CompiledAccess access) : INavigationService
{
    /// <summary>The kinds whose artifacts are a document's structure.</summary>
    public static IReadOnlyList<string> StructureKinds { get; } = [ArtifactKinds.PageIndex, ArtifactKinds.Tree];

    private static readonly System.Text.Json.JsonSerializerOptions _web = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>The most claims a structure gives.</summary>
    public const int MaximumClaims = 20;

    /// <summary>The most sections an outline in a routing gives.</summary>
    public const int OutlineLength = 6;

    public async Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> requested, CancellationToken cancellationToken)
    {
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        return readable.Count > 0 && await context.Artifacts.AsNoTracking()
            .AnyAsync(artifact => readable.Contains(artifact.DatasetId) && (artifact.Kind == ArtifactKinds.PageIndex || artifact.Kind == ArtifactKinds.Tree || artifact.Kind == ArtifactKinds.Graph), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> requested, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var words = Words(query);
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        if (words.Count == 0 || readable.Count == 0)
        {
            return [];
        }

        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => readable.Contains(artifact.DatasetId) && artifact.DocumentId != null && (artifact.Kind == ArtifactKinds.PageIndex || artifact.Kind == ArtifactKinds.Tree) && !artifact.Slug.StartsWith("claim/"))
            .Select(artifact => new { artifact.DatasetId, Document = artifact.DocumentId!.Value, artifact.Kind, artifact.Slug, artifact.Title, artifact.Summary, artifact.Body })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var scored = rows.GroupBy(row => (row.DatasetId, row.Document))
            .Select(group =>
            {
                var text = Words(string.Join(' ', group.Select(row => $"{row.Title} {row.Summary ?? BodyText(row.Body)}")));
                var score = (double)words.Count(text.Contains) / words.Count;
                var outline = group.Where(row => row.Kind == ArtifactKinds.PageIndex && row.Slug != "section/").Select(row => row.Title)
                    .Concat(group.Where(row => row.Kind == ArtifactKinds.Tree && row.Slug.StartsWith("tree/1/", StringComparison.Ordinal)).Select(row => row.Title))
                    .Distinct(StringComparer.Ordinal).Take(OutlineLength).ToList();
                return (group.Key.DatasetId, group.Key.Document, Score: score, Outline: outline);
            })
            .Where(entry => entry.Score > 0)
            .OrderByDescending(entry => entry.Score).ThenBy(entry => entry.Document.Value)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
        var names = await datasets.DocumentNamesAsync([.. scored.Select(entry => entry.Document)], cancellationToken).ConfigureAwait(false);
        return [.. scored.Select(entry => new NavigatedDocument(entry.DatasetId, entry.Document, names.GetValueOrDefault(entry.Document) ?? "Document", entry.Outline, Math.Round(entry.Score, 3)))];
    }

    public async Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> requested, DocumentId document, string? query, CancellationToken cancellationToken)
    {
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => readable.Contains(artifact.DatasetId) && artifact.DocumentId == document && (artifact.Kind == ArtifactKinds.PageIndex || artifact.Kind == ArtifactKinds.Tree))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return null;
        }

        var compiled = rows.Select(row => (Row: row, Artifact: ArtifactStore.ToCompiled(row))).ToList();
        var sections = compiled.Where(entry => entry.Row.Kind == ArtifactKinds.PageIndex).ToList();
        var order = sections.OrderByDescending(entry => entry.Artifact.SourceChunkIds.Count).FirstOrDefault().Artifact?.SourceChunkIds
            .Select((id, index) => (id, index)).ToDictionary(entry => entry.id, entry => entry.index, StringComparer.Ordinal) ?? [];
        var outline = sections
            .OrderBy(entry => entry.Artifact.SourceChunkIds.Count == 0 ? int.MaxValue : entry.Artifact.SourceChunkIds.Min(id => order.GetValueOrDefault(id, int.MaxValue)))
            .ThenBy(entry => Level(entry.Artifact))
            .Select(entry => new StructureSection(entry.Artifact.Title, Level(entry.Artifact), Pages(entry.Artifact), entry.Artifact.SourceChunkIds))
            .ToList();
        var words = query is null ? new HashSet<string>(StringComparer.Ordinal) : Words(query);
        var claims = compiled.Where(entry => entry.Row.Kind == ArtifactKinds.Tree && entry.Artifact.Fields.GetValueOrDefault(CompiledRecords.Field) == "claim")
            .Select(entry => new ClaimLine(entry.Artifact.Body, entry.Artifact.Fields.GetValueOrDefault("quote") ?? string.Empty, entry.Artifact.Fields.GetValueOrDefault("chunk_id") ?? (entry.Artifact.SourceChunkIds.Count > 0 ? entry.Artifact.SourceChunkIds[0] : string.Empty)))
            .Select(claim => (Claim: claim, Score: words.Count == 0 ? 1 : (double)words.Count(Words($"{claim.Statement} {claim.Quote}").Contains) / words.Count))
            .Where(entry => entry.Score > 0)
            .OrderByDescending(entry => entry.Score).ThenBy(entry => order.GetValueOrDefault(entry.Claim.ChunkId, int.MaxValue))
            .Take(MaximumClaims).Select(entry => entry.Claim).ToList();
        return new DocumentStructure(rows[0].DatasetId, document, outline, claims);
    }

    public async Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken)
    {
        var readable = await ReadableAsync([dataset], cancellationToken).ConfigureAwait(false);
        if (readable.Count == 0)
        {
            return [];
        }

        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => artifact.DatasetId == dataset && artifact.DocumentId == document && artifact.Kind == ArtifactKinds.PageIndex)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ArtifactStore.ToCompiled).Where(section => section.SourceChunkIds.Contains(chunkId))
            .OrderBy(section => section.SourceChunkIds.Count).ThenByDescending(Level).FirstOrDefault()?.SourceChunkIds ?? [];
    }

    public async Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> requested, string query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var words = Words(query);
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        if (words.Count == 0 || readable.Count == 0)
        {
            return [];
        }

        // Only the entities the caller may see, as they may see them (C5.4).
        var visible = await access.VisibleAsync(await context.Artifacts.AsNoTracking()
            .Where(artifact => readable.Contains(artifact.DatasetId) && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith("entity/"))
            .ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var entities = visible.ToDictionary(entry => entry.Row.Id, entry => entry.Row);
        var compiledOf = visible.ToDictionary(entry => entry.Row.Id, entry => entry.Compiled);

        // An entity is named when every word of one of its names is in the query.
        var named = entities.Values.Where(row =>
        {
            var compiled = compiledOf[row.Id];
            return (compiled.Fields.GetValueOrDefault("aliases") ?? row.Title).Split("; ").Append(row.Title)
                .Any(name => Words(name) is { Count: > 0 } nameWords && nameWords.All(words.Contains));
        }).Take(5).ToList();
        if (named.Count == 0)
        {
            return [];
        }

        var ids = named.Select(row => row.Id).ToList();
        var edges = await context.Edges.AsNoTracking().Where(edge => ids.Contains(edge.FromId) || ids.Contains(edge.ToId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. named.Select(row => new GraphNeighbourhood(
            row.DatasetId,
            row.Title,
            [.. edges.Where(edge => edge.FromId == row.Id || edge.ToId == row.Id).OrderByDescending(edge => edge.Weight)
                .Select(edge => edge.FromId == row.Id ? edge.ToId : edge.FromId)
                .Where(entities.ContainsKey)
                .SelectMany(neighbour => compiledOf[neighbour].SourceChunkIds)
                .Distinct(StringComparer.Ordinal)]))];
    }

    public async Task<IReadOnlyList<GraphEntity>> EntitiesAsync(IReadOnlyList<DatasetId> requested, string? query, IReadOnlyList<string>? keys, int limit, CancellationToken cancellationToken)
    {
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        if (readable.Count == 0)
        {
            return [];
        }

        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => readable.Contains(artifact.DatasetId) && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith("entity/") && (keys == null || keys.Contains(artifact.Slug)))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var words = query is null ? null : Words(query);
        return [.. (await access.VisibleAsync(rows, cancellationToken).ConfigureAwait(false))
            .Select(entry => (Entry: entry, Score: words is null or { Count: 0 } ? 1.0 : (double)words.Count(Words($"{entry.Row.Title} {entry.Compiled.Fields.GetValueOrDefault("aliases")} {entry.Compiled.Body}").Contains) / words.Count))
            .Where(scored => scored.Score > 0)
            .OrderByDescending(scored => scored.Score).ThenBy(scored => scored.Entry.Row.Title, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(scored => Entity(scored.Entry.Row, scored.Entry.Compiled))];
    }

    public async Task<IReadOnlyList<GraphCommunity>> CommunitiesAsync(IReadOnlyList<DatasetId> requested, int? level, int limit, CancellationToken cancellationToken)
    {
        var readable = await ReadableAsync(requested, cancellationToken).ConfigureAwait(false);
        if (readable.Count == 0)
        {
            return [];
        }

        var prefix = level is { } at ? $"community/{at.ToString(System.Globalization.CultureInfo.InvariantCulture)}/" : "community/";
        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => readable.Contains(artifact.DatasetId) && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith(prefix))
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // A community that rests on a document the caller may not read is left out (L07, section 4).
        var visible = await access.VisibleAsync(rows, cancellationToken).ConfigureAwait(false);
        var parents = ParentsOf(visible.Select(entry => entry.Compiled));
        return [.. visible.Select(entry => Community(entry.Row, entry.Compiled, parents))
            .OrderByDescending(community => community.Rating).ThenByDescending(community => community.Members.Count).ThenBy(community => community.Key, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, 500))];
    }

    public async Task<GraphCommunity?> CommunityAsync(DatasetId dataset, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if ((await ReadableAsync([dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return null;
        }

        var rows = await context.Artifacts.AsNoTracking()
            .Where(artifact => artifact.DatasetId == dataset && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith("community/"))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var visible = await access.VisibleAsync(rows.Where(row => row.Slug == key), cancellationToken).ConfigureAwait(false);
        if (visible is not [var found])
        {
            return null;
        }

        var parents = ParentsOf(rows.Select(ArtifactStore.ToCompiled));
        return Community(found.Row, found.Compiled, parents);
    }

    // The parent of each community: the community of the level above whose children name it.
    private static Dictionary<string, string> ParentsOf(IEnumerable<CompiledArtifact> communities)
    {
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var community in communities)
        {
            foreach (var child in CommunityFields.List(community, "children"))
            {
                parents.TryAdd(child, community.Key);
            }
        }

        return parents;
    }

    private static GraphCommunity Community(Artifact row, CompiledArtifact compiled, Dictionary<string, string> parents)
    {
        var findings = compiled.Fields.GetValueOrDefault("findings") is { Length: > 0 } json
            ? System.Text.Json.JsonSerializer.Deserialize<List<CommunityFinding>>(json, _web) ?? []
            : [];
        return new GraphCommunity(
            row.DatasetId,
            row.Slug,
            CommunityFields.Level(compiled),
            row.Title,
            compiled.Fields.GetValueOrDefault("summary") ?? compiled.Body,
            double.TryParse(compiled.Fields.GetValueOrDefault("rating"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rating) ? rating : 0)
        {
            Findings = findings,
            Members = CommunityFields.List(compiled, "members"),
            Children = CommunityFields.List(compiled, "children"),
            Parent = parents.GetValueOrDefault(row.Slug),
            SourceDocuments = CompiledAccess.SourcesOf(row, compiled),
            Fallback = compiled.Fields.GetValueOrDefault("fallback") == "true",
        };
    }

    public async Task<IReadOnlyList<GraphRelation>> RelationsAsync(DatasetId dataset, string key, int depth, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var readable = await ReadableAsync([dataset], cancellationToken).ConfigureAwait(false);
        if (readable.Count == 0)
        {
            return [];
        }

        var visible = (await access.VisibleAsync(await context.Artifacts.AsNoTracking()
            .Where(artifact => artifact.DatasetId == dataset && artifact.Kind == ArtifactKinds.Graph && artifact.Slug.StartsWith("entity/"))
            .ToListAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false)).ToDictionary(entry => entry.Row.Id);
        if (visible.Values.FirstOrDefault(entry => entry.Row.Slug == key) is not { Row: not null } start)
        {
            return [];
        }

        var edges = await context.Edges.AsNoTracking().Where(edge => edge.DatasetId == dataset).ToListAsync(cancellationToken).ConfigureAwait(false);
        var readableChunks = visible.Values.SelectMany(entry => entry.Compiled.SourceChunkIds).ToHashSet(StringComparer.Ordinal);
        var relations = new List<GraphRelation>();
        var frontier = new HashSet<Guid> { start.Row.Id };
        var seen = new HashSet<Guid>();
        for (var level = 1; level <= Math.Clamp(depth, 1, 2); level++)
        {
            var next = new HashSet<Guid>();
            foreach (var edge in edges.Where(edge => (frontier.Contains(edge.FromId) || frontier.Contains(edge.ToId)) && seen.Add(edge.Id)).OrderByDescending(edge => edge.Weight))
            {
                if (!visible.TryGetValue(edge.FromId, out var from) || !visible.TryGetValue(edge.ToId, out var to))
                {
                    continue;
                }

                relations.Add(new GraphRelation(from.Row.Slug, to.Row.Slug, edge.Relation, edge.Weight, level)
                {
                    FromName = from.Row.Title,
                    ToName = to.Row.Title,
                    SourceChunkIds = [.. (System.Text.Json.JsonSerializer.Deserialize<List<string>>(edge.Sources) ?? []).Where(readableChunks.Contains)],
                });
                next.Add(frontier.Contains(edge.FromId) ? edge.ToId : edge.FromId);
            }

            frontier = next;
        }

        return [.. relations.OrderBy(relation => relation.Depth).ThenByDescending(relation => relation.Weight).Take(Math.Clamp(limit, 1, 500))];
    }

    private static GraphEntity Entity(PrismRag.Compilation.Domain.Artifact row, CompiledArtifact compiled) =>
        new(row.DatasetId, row.Slug, row.Title, compiled.Fields.GetValueOrDefault("type") ?? string.Empty, compiled.Body)
        {
            Aliases = [.. (compiled.Fields.GetValueOrDefault("aliases") ?? string.Empty).Split("; ", StringSplitOptions.RemoveEmptyEntries)],
            SourceDocuments = CompiledAccess.SourcesOf(row, compiled),
            SourceChunkIds = compiled.SourceChunkIds,
        };

    /// <summary>The words of a text that matching counts: letters and digits, upper case, of at least three characters.</summary>
    public static IReadOnlySet<string> Words(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new HashSet<string>(StringComparer.Ordinal);
        var word = new StringBuilder();
        foreach (var character in text.ToUpperInvariant().Append(' '))
        {
            if (char.IsLetterOrDigit(character))
            {
                word.Append(character);
            }
            else
            {
                if (word.Length >= 3)
                {
                    words.Add(word.ToString());
                }

                word.Clear();
            }
        }

        return words;
    }

    private async Task<List<DatasetId>> ReadableAsync(IReadOnlyList<DatasetId> requested, CancellationToken cancellationToken) =>
        [.. (await datasets.ReadableAsync(requested, cancellationToken).ConfigureAwait(false)).Select(dataset => dataset.Id)];

    private static int Level(CompiledArtifact section) => int.TryParse(section.Fields.GetValueOrDefault("level"), System.Globalization.CultureInfo.InvariantCulture, out var level) ? level : 0;

    private static string? Pages(CompiledArtifact section) =>
        section.Fields.GetValueOrDefault("first_page") is { Length: > 0 } first && section.Fields.GetValueOrDefault("last_page") is { Length: > 0 } last
            ? first == last ? first : $"{first}-{last}"
            : null;

    private static string BodyText(string body)
    {
        using var json = System.Text.Json.JsonDocument.Parse(body);
        return json.RootElement.TryGetProperty("body", out var text) && text.ValueKind == System.Text.Json.JsonValueKind.String ? text.GetString()! : string.Empty;
    }
}

/// <summary>The fields of a community artifact as the graph compiler writes them (C5.6).</summary>
internal static class CommunityFields
{
    /// <summary>The community's level, or -1.</summary>
    public static int Level(CompiledArtifact community) =>
        int.TryParse(community.Fields.GetValueOrDefault("level"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var level) ? level : -1;

    /// <summary>A list field, <c>members</c> or <c>children</c>, held as a JSON array of keys.</summary>
    public static IReadOnlyList<string> List(CompiledArtifact community, string field)
    {
        if (community.Fields.GetValueOrDefault(field) is not { Length: > 0 } json)
        {
            return [];
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }
}

using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// The index records of a dataset's graph entities (L07, section 3.3; C5.4): one record of kind <c>entity</c> for each
/// entity a graph compilation wrote, with its name, type, merged description, aliases and the documents it rests on, and
/// the embedding of name, type and description; the records of entities it removed are deleted. The same for the graph's
/// communities (C5.6): one record of kind <c>community</c> for each community written, with its level, title, summary and
/// findings, and the embedding of title and summary; and the wiki's pages (C5.8): one record of kind <c>wiki</c> for each page
/// written, with its title and text. A search leaves entities and communities out unless it names them, finds wiki pages by
/// default, and shows any of them only to a caller who may read every document it rests on.
/// </summary>
internal static class EntityRecords
{
    /// <summary>
    /// The record's id for an entity of a dataset: <c>key@dataset</c>, stable so that compiling again replaces it, and from
    /// which a strategy that found the record takes the entity's key (C5.5).
    /// </summary>
    public static string RecordId(DatasetId dataset, string key) => $"{key}@{dataset}";

    /// <summary>Writes the records of the entities written and deletes those of the entities removed; answers how many were written.</summary>
    public static async Task<int> SyncAsync(
        ISearchIndexProvider search,
        IDatasetCatalog datasets,
        IEmbeddingGenerator<string, Embedding<float>>? embeddings,
        WorkspaceId workspace,
        DatasetId dataset,
        IReadOnlyList<CompiledArtifact> written,
        IReadOnlyCollection<string> deleted,
        CancellationToken cancellationToken)
    {
        var entities = written.Where(IsRecord).ToList();
        var removed = deleted.Where(key => KindOf(key) is not null).ToList();
        if ((entities.Count == 0 && removed.Count == 0) || (await datasets.ReadableAsync([dataset], cancellationToken).ConfigureAwait(false)) is not [var found])
        {
            return 0;
        }

        var spec = ChunkCollection.Spec(found.EmbeddingDimensions);
        await search.EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
        var index = search.GetIndex(spec.Name);
        var scope = new IndexScope(workspace, [dataset]);
        if (removed.Count > 0)
        {
            await index.DeleteAsync(scope, Filter.And(Filter.In(IndexFields.Kind, CompiledRecords.Entity, CompiledRecords.Community, CompiledRecords.Wiki), Filter.In(IndexFields.ChunkId, [.. removed.Select(key => (FilterValue)key)])), cancellationToken).ConfigureAwait(false);
        }

        if (entities.Count == 0 || embeddings is null)
        {
            return 0;
        }

        var texts = entities.Select(entity => KindOf(entity.Key) switch
        {
            CompiledRecords.Community => $"{entity.Title}: {entity.Fields.GetValueOrDefault("summary") ?? entity.Body}",
            CompiledRecords.Wiki => $"{entity.Title}\n{(entity.Body.Length > 6000 ? entity.Body[..6000] : entity.Body)}",
            _ => $"{entity.Title} ({entity.Fields.GetValueOrDefault("type")}): {entity.Body}",
        }).ToList();
        var vectors = await embeddings.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
        var records = entities.Select((entity, position) => new IndexRecord
        {
            Id = RecordId(dataset, entity.Key),
            Workspace = workspace,
            Dataset = dataset,
            Document = null,
            Generation = 0,
            Fields = KindOf(entity.Key) == CompiledRecords.Community ? CommunityFields(entity) : KindOf(entity.Key) == CompiledRecords.Wiki ? WikiFields(entity) : new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = CompiledRecords.Entity,
                [IndexFields.ChunkId] = entity.Key,
                [IndexFields.Title] = entity.Title,
                [IndexFields.Text] = entity.Body,
                [IndexFields.Keywords] = (entity.Fields.GetValueOrDefault("aliases") ?? string.Empty).Split("; ", StringSplitOptions.RemoveEmptyEntries),
                [IndexFields.EntityType] = entity.Fields.GetValueOrDefault("type") ?? string.Empty,
                [IndexFields.SourceDocuments] = (entity.Fields.GetValueOrDefault(CompiledRecords.SourceDocuments) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
                [IndexFields.Available] = true,
            },
            Vector = vectors[position].Vector,
        }).ToList();
        await index.UpsertAsync(records, cancellationToken).ConfigureAwait(false);
        return records.Count;
    }

    /// <summary>The kind of record an artifact's key gives: <c>entity</c>, <c>community</c>, or null.</summary>
    public static string? KindOf(string key) =>
        key.StartsWith("entity/", StringComparison.Ordinal) ? CompiledRecords.Entity
        : key.StartsWith("community/", StringComparison.Ordinal) ? CompiledRecords.Community
        : key.StartsWith("wiki/", StringComparison.Ordinal) ? CompiledRecords.Wiki
        : null;

    private static bool IsRecord(CompiledArtifact artifact) => KindOf(artifact.Key) is not null;

    private static Dictionary<string, object?> WikiFields(CompiledArtifact page) => new(StringComparer.Ordinal)
    {
        [IndexFields.Kind] = CompiledRecords.Wiki,
        [IndexFields.ChunkId] = page.Key,
        [IndexFields.Title] = page.Title,
        [IndexFields.Text] = page.Body,
        [IndexFields.SourceDocuments] = (page.Fields.GetValueOrDefault(CompiledRecords.SourceDocuments) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
        [IndexFields.Available] = true,
    };

    private static Dictionary<string, object?> CommunityFields(CompiledArtifact community) => new(StringComparer.Ordinal)
    {
        [IndexFields.Kind] = CompiledRecords.Community,
        [IndexFields.ChunkId] = community.Key,
        [IndexFields.Title] = community.Title,
        [IndexFields.Text] = community.Body,
        [IndexFields.Summary] = community.Fields.GetValueOrDefault("summary") ?? string.Empty,
        [IndexFields.Level] = long.TryParse(community.Fields.GetValueOrDefault("level"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var level) ? level : 0L,
        [IndexFields.SourceDocuments] = (community.Fields.GetValueOrDefault(CompiledRecords.SourceDocuments) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries),
        [IndexFields.Available] = true,
    };
}

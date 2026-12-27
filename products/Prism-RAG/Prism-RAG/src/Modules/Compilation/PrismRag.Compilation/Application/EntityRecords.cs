using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>
/// The index records of a dataset's graph entities (L07, section 3.3; C5.4): one record of kind <c>entity</c> for each
/// entity a graph compilation wrote, with its name, type, merged description, aliases and the documents it rests on, and
/// the embedding of name, type and description; the records of entities it removed are deleted. A search leaves the kind
/// out unless it names it, and retrieval shows an entity record only to a caller who may read every document it rests on.
/// </summary>
internal static class EntityRecords
{
    /// <summary>The record's id for an entity of a dataset: stable, so that compiling again replaces it.</summary>
    public static string RecordId(DatasetId dataset, string key) =>
        "entity-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{dataset}|{key}")))[..40];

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
        var entities = written.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal)).ToList();
        var removed = deleted.Where(key => key.StartsWith("entity/", StringComparison.Ordinal)).ToList();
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
            await index.DeleteAsync(scope, Filter.And(Filter.Eq(IndexFields.Kind, CompiledRecords.Entity), Filter.In(IndexFields.ChunkId, [.. removed.Select(key => (FilterValue)key)])), cancellationToken).ConfigureAwait(false);
        }

        if (entities.Count == 0 || embeddings is null)
        {
            return 0;
        }

        var texts = entities.Select(entity => $"{entity.Title} ({entity.Fields.GetValueOrDefault("type")}): {entity.Body}").ToList();
        var vectors = await embeddings.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
        var records = entities.Select((entity, position) => new IndexRecord
        {
            Id = RecordId(dataset, entity.Key),
            Workspace = workspace,
            Dataset = dataset,
            Document = null,
            Generation = 0,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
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
}

using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Contracts;

/// <summary>
/// The toolset of agentic retrieval over the chunk reader and the navigation of compiled knowledge (C1.6): the logic that
/// was in the retrieval tool plugin, which now only formats these results for a model. Access lists are applied by the
/// chunk reader on every operation, and a compiled outline is shown only for a document the caller may read. It is a
/// contract type because it is pure logic over two contracts, so that an agent runtime that holds a chunk reader builds
/// the same toolset the module registers.
/// </summary>
/// <param name="reader">The chunk reader.</param>
/// <param name="navigation">The navigation of compiled knowledge, when the Compilation module is present.</param>
public sealed class RetrievalToolset(IChunkReader reader, IEnumerable<INavigationService> navigation) : IRetrievalToolset
{
    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string? pattern, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return Error.Validation(RetrievalToolErrors.PatternMissing, "Give a regular expression to search for.");
        }

        return await reader.GrepAsync(scope, pattern, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordAsync(ChunkScope scope, IReadOnlyList<string>? queries, CancellationToken cancellationToken) =>
        RankedAsync(scope, queries, (reader.Modes & ChunkSearchModes.Keyword) != 0, reader.SearchKeywordsAsync, "Keyword search", cancellationToken);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, IReadOnlyList<string>? queries, CancellationToken cancellationToken) =>
        RankedAsync(scope, queries, (reader.Modes & ChunkSearchModes.Semantic) != 0, reader.SearchSemanticAsync, "Semantic search", cancellationToken);

    /// <inheritdoc />
    public async Task<Result<ChunkListing>> ReadChunksAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunkIds, int neighbours, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (chunkIds is not { Count: >= 1 and <= RetrievalToolLimits.MaximumChunks })
        {
            return Error.Validation(RetrievalToolErrors.ChunksInvalid, $"Give one to {RetrievalToolLimits.MaximumChunks} ref numbers.");
        }

        return await reader.ListAsync(scope, document, chunkIds, Math.Clamp(neighbours, 0, RetrievalToolLimits.MaximumNeighbours), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string? logic, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (conditions is not { Count: > 0 } || conditions.Any(condition => condition is null || string.IsNullOrWhiteSpace(condition.Key) || string.IsNullOrWhiteSpace(condition.Operator)))
        {
            return Error.Validation(RetrievalToolErrors.ConditionsInvalid, "Give at least one condition, each with a key and an operator.");
        }

        return await reader.SearchMetadataAsync(scope, conditions, logic ?? "and", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<NavigatedDocument>>> NavigateTreeAsync(ChunkScope scope, string? query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (navigation.FirstOrDefault() is not { } service)
        {
            return Error.Unprocessable(RetrievalToolErrors.NavigationUnavailable, "The datasets have no compiled knowledge to navigate.");
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return Error.Validation(RetrievalToolErrors.QueryMissing, "Give a query.");
        }

        var routed = await service.RouteAsync(scope.Datasets, query, RetrievalToolLimits.RouteLimit, cancellationToken).ConfigureAwait(false);
        var visible = new List<NavigatedDocument>(routed.Count);
        foreach (var found in routed.Where(found => scope.Documents is null || scope.Documents.Contains(found.Document)))
        {
            // A compiled outline of a document the caller's access lists keep from them is not shown (FR-CON-011).
            if (await VisibleAsync(scope, found.Document, cancellationToken).ConfigureAwait(false))
            {
                visible.Add(found);
            }
        }

        return visible;
    }

    /// <inheritdoc />
    public async Task<Result<GraphContext>> GraphNeighboursAsync(ChunkScope scope, string? query, int depth, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (navigation.FirstOrDefault() is not { } service || !await service.HasArtifactsAsync(scope.Datasets, cancellationToken).ConfigureAwait(false))
        {
            return Error.Unprocessable(RetrievalToolErrors.NavigationUnavailable, "The datasets have no compiled graph to navigate.");
        }

        if (string.IsNullOrWhiteSpace(query))
        {
            return Error.Validation(RetrievalToolErrors.QueryMissing, "Give the name of an entity, or words its description holds.");
        }

        // The navigation rebuilds entities and relations from the documents the caller may read (C5.4).
        var entities = await service.EntitiesAsync(scope.Datasets, query, null, RetrievalToolLimits.RouteLimit, cancellationToken).ConfigureAwait(false);
        var relations = await Task.WhenAll(entities.Select(entity => service.RelationsAsync(entity.Dataset, entity.Key, Math.Clamp(depth, 1, 2), RetrievalToolLimits.NeighbourLimit, cancellationToken))).ConfigureAwait(false);
        return new GraphContext(entities, [.. relations.SelectMany(list => list).DistinctBy(relation => (relation.From, relation.To, relation.Relation))]);
    }

    /// <inheritdoc />
    public async Task<Result<DocumentStructure?>> NavigateStructureAsync(ChunkScope scope, DocumentId document, string? query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (navigation.FirstOrDefault() is not { } service)
        {
            return Error.Unprocessable(RetrievalToolErrors.NavigationUnavailable, "The datasets have no compiled knowledge to navigate.");
        }

        if ((scope.Documents is { } allowed && !allowed.Contains(document)) || !await VisibleAsync(scope, document, cancellationToken).ConfigureAwait(false))
        {
            return Error.NotFound(RetrievalToolErrors.DocumentUnreadable, "The document is not one this search may read.");
        }

        return await service.StructureAsync(scope.Datasets, document, query, cancellationToken).ConfigureAwait(false);
    }

    // Whether the caller may read the document: the chunk reader finds it only then.
    private async Task<bool> VisibleAsync(ChunkScope scope, DocumentId document, CancellationToken cancellationToken) =>
        (await reader.ListAsync(scope with { Documents = [document] }, document, [], 0, cancellationToken).ConfigureAwait(false)).IsSuccess;

    private static async Task<Result<IReadOnlyList<ChunkHit>>> RankedAsync(
        ChunkScope scope,
        IReadOnlyList<string>? queries,
        bool offered,
        Func<ChunkScope, string, int, CancellationToken, Task<Result<IReadOnlyList<ChunkHit>>>> search,
        string what,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (!offered)
        {
            return Error.Unprocessable(RetrievalToolErrors.ModeUnavailable, $"{what} is not available for these datasets; use grep_chunks or the other search.");
        }

        var asked = (queries ?? []).Where(query => !string.IsNullOrWhiteSpace(query)).Select(query => query.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (asked.Count is < 1 or > RetrievalToolLimits.MaximumQueries)
        {
            return Error.Validation(RetrievalToolErrors.QueriesInvalid, $"Give one to {RetrievalToolLimits.MaximumQueries} queries.");
        }

        var best = new Dictionary<string, ChunkHit>(StringComparer.Ordinal);
        foreach (var query in asked)
        {
            var found = await search(scope, query, RetrievalToolLimits.PerQuery, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure)
            {
                return found.Error;
            }

            foreach (var hit in found.Value)
            {
                if (!best.TryGetValue(hit.Chunk.Id, out var known) || known.Chunk.Relevance < hit.Chunk.Relevance)
                {
                    best[hit.Chunk.Id] = hit;
                }
            }
        }

        return best.Values.OrderByDescending(hit => hit.Chunk.Relevance).ThenBy(hit => hit.Chunk.Id, StringComparer.Ordinal).Take(RetrievalToolLimits.MaximumPassages).ToList();
    }
}

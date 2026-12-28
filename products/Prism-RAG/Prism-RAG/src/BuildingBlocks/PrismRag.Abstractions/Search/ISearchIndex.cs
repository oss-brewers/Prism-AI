using PrismRag.Abstractions.Errors;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Search;

/// <summary>A search store. It owns collections and hands out an index for each.</summary>
public interface ISearchIndexProvider
{
    /// <summary>The provider key configuration selects it by.</summary>
    string Key { get; }

    /// <summary>What the store can do itself.</summary>
    SearchCapabilities Capabilities { get; }

    /// <summary>Creates the collection if it is missing and adds any field it lacks. It never removes or changes a field.</summary>
    Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken);

    /// <summary>Removes a collection and every record in it.</summary>
    Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken);

    /// <summary>The index over one collection.</summary>
    ISearchIndex GetIndex(CollectionName name);

    /// <summary>What the store knows about a collection.</summary>
    Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken);

    /// <summary>
    /// The collections the store holds, by the names the platform gave them, whichever datasets the platform's rows still
    /// name (L03, section 3; C7.2): what a tenant's erasure, its completeness check and a migration of the schema look in.
    /// A store that cannot list them refuses, which a plugin written before C7.2 does by this default.
    /// </summary>
    /// <exception cref="CapabilityNotSupportedException">The store cannot list its collections.</exception>
    Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken) =>
        throw new CapabilityNotSupportedException(Key, nameof(ListCollectionsAsync));
}

/// <summary>The records of one collection. Every read and write is confined to an <see cref="IndexScope"/>.</summary>
public interface ISearchIndex
{
    /// <summary>Writes records, replacing any with the same id.</summary>
    Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken);

    /// <summary>Deletes the records of the scope that pass the filter, and returns how many.</summary>
    Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken);

    /// <summary>Changes fields of the records of the scope that pass the filter, and returns how many.</summary>
    Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken);

    /// <summary>Reads one record by id, or null when the scope holds no such record.</summary>
    Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken);

    /// <summary>Searches.</summary>
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken);

    /// <summary>Walks the records of a scope in a stable order.</summary>
    IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken cancellationToken);

    /// <summary>Counts records by the values of a field.</summary>
    Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Counts the records of the collection by tenant and dataset, available or not: those of one tenant, or of every tenant
    /// when none is named, in an order of tenant then dataset. It is the one read that names no datasets, so that it finds
    /// the records of a dataset whose rows are already gone (L03, section 3; C7.2). Only the system scope asks it: a
    /// tenant's erasure and its completeness check, and a migration of the schema that copies every record. A store that
    /// cannot answer refuses, which a plugin written before C7.2 does by this default.
    /// </summary>
    /// <exception cref="CapabilityNotSupportedException">The store cannot count records across datasets.</exception>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken) =>
        throw new CapabilityNotSupportedException("search", nameof(CountScopesAsync));
}

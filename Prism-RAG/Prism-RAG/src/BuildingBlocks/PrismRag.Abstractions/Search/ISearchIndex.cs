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
}

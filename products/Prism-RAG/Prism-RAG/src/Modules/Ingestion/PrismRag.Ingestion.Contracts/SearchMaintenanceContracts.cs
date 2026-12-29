using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Contracts;

/// <summary>
/// Copies every record of the search store the hosts use into another (design document 03, section 13.1); or, with
/// <see cref="Schema"/>, brings every collection of the store the hosts use to the schema of this build (L03, section 2.1;
/// C7.2, <c>prism-rag admin search migrate --schema</c>).
/// </summary>
/// <param name="Target">The provider key of the store to copy into, such as <c>qdrant</c>; its plugin must be enabled. None with <see cref="Schema"/>.</param>
public sealed record SearchMigrationRequest(string? Target = null)
{
    /// <summary>
    /// Migrates the schema of the store the hosts use instead of copying it: a store that can add fields in place has them
    /// added; any other has each collection of an older schema rebuilt under its name from its own records, as an operation
    /// that carries on where it stopped.
    /// </summary>
    public bool Schema { get; init; }
}

/// <summary>
/// Copies every blob of the store the hosts use into another (WP-9.6, <c>prism-rag admin storage migrate</c>), each read back
/// and verified by its hash; a migration started again skips what the target holds already.
/// </summary>
/// <param name="Target">The provider key of the store to copy into, such as <c>s3</c>; its plugin must be enabled.</param>
public sealed record StorageMigrationRequest(string Target)
{
    /// <summary>Only the blobs of this workspace; every blob of the store when none is given.</summary>
    public TenantId? TenantId { get; init; }
}

/// <summary>What a migration of the blob store did, as its operation's result.</summary>
/// <param name="Source">The provider key of the store copied from.</param>
/// <param name="Target">The provider key of the store copied into.</param>
/// <param name="Copied">The blobs copied and verified by this run.</param>
/// <param name="Skipped">The blobs the target held already with the same content.</param>
/// <param name="Bytes">The bytes copied by this run.</param>
public sealed record StorageMigrationResult(string Source, string Target, long Copied, long Skipped, long Bytes);

/// <summary>Compares the search store the hosts use with another, dataset by dataset.</summary>
/// <param name="Target">The provider key of the store to compare with.</param>
/// <param name="Samples">How many records of each dataset are read back from the other store and compared.</param>
public sealed record SearchVerificationRequest(string Target, int Samples = 3)
{
    /// <summary>The most samples one dataset may have.</summary>
    public const int MaximumSamples = 50;
}

/// <summary>Builds the search index again from the stage results and the embedding cache, every dataset or those named.</summary>
/// <param name="DatasetIds">The datasets; none for every dataset of every workspace.</param>
public sealed record SearchRebuildRequest(IReadOnlyList<DatasetId>? DatasetIds = null);

/// <summary>Embeds every chunk of a dataset again with another model (FR-DS-004).</summary>
/// <param name="Model">The embedding model, as <c>model@instance@provider</c>.</param>
public sealed record ReembedRequest(string Model);

/// <summary>A maintenance operation started; follow it at <c>/rag/v1/operations/{operationId}</c>.</summary>
/// <param name="OperationId">The operation.</param>
public sealed record SearchOperationAccepted(Guid OperationId);

/// <summary>What a migration copied, as its operation's result.</summary>
/// <param name="Source">The provider key of the store copied from.</param>
/// <param name="Target">The provider key of the store copied into.</param>
/// <param name="Datasets">The datasets copied by this run.</param>
/// <param name="Records">The records copied by this run.</param>
/// <param name="Resumed">The datasets an earlier run had copied, which this one did not copy again.</param>
public sealed record SearchMigrationResult(string Source, string Target, int Datasets, long Records, int Resumed);

/// <summary>What a migration of the schema did to one collection.</summary>
/// <param name="Collection">The collection, such as <c>chunks_d1024</c>.</param>
/// <param name="Mode">
/// <c>altered</c>: the store added the fields it lacked in place; <c>current</c>: it held every field already;
/// <c>rebuilt</c>: it was copied with the new schema under a staging name, then rebuilt under its own from that copy.
/// </param>
/// <param name="Records">The records a rebuild copied back under the collection's name; 0 otherwise.</param>
public sealed record CollectionSchemaMigration(string Collection, string Mode, long Records)
{
    /// <summary>The fields were added in place.</summary>
    public const string Altered = "altered";

    /// <summary>The collection held every field already.</summary>
    public const string Current = "current";

    /// <summary>The collection was rebuilt from its own records.</summary>
    public const string Rebuilt = "rebuilt";
}

/// <summary>What a migration of the schema did, as its operation's result.</summary>
/// <param name="Store">The provider key of the store the hosts use.</param>
/// <param name="Collections">Each collection of the platform the store holds.</param>
public sealed record SearchSchemaMigrationResult(string Store, IReadOnlyList<CollectionSchemaMigration> Collections);

/// <summary>How one dataset compares in two stores.</summary>
/// <param name="DatasetId">The dataset.</param>
/// <param name="TenantId">Its workspace.</param>
/// <param name="SourceRecords">Its records in the store the hosts use.</param>
/// <param name="TargetRecords">Its records in the other.</param>
/// <param name="Samples">The records read back from the other store.</param>
/// <param name="SampleMismatches">The samples the other store does not hold alike: missing, or with another text, generation or vector.</param>
public sealed record DatasetVerification(DatasetId DatasetId, TenantId TenantId, long SourceRecords, long TargetRecords, int Samples, int SampleMismatches)
{
    /// <summary>True when the counts are the same and every sample is held alike.</summary>
    public bool Matches => SourceRecords == TargetRecords && SampleMismatches == 0;
}

/// <summary>What a verification found, as its operation's result.</summary>
/// <param name="Source">The provider key of the store the hosts use.</param>
/// <param name="Target">The provider key of the other.</param>
/// <param name="Matches">True when every dataset matches.</param>
/// <param name="Datasets">Each dataset.</param>
public sealed record SearchVerificationResult(string Source, string Target, bool Matches, IReadOnlyList<DatasetVerification> Datasets);

/// <summary>What a rebuild started, as its operation's result.</summary>
/// <param name="Datasets">The datasets rebuilt.</param>
/// <param name="Documents">The documents whose runs were started.</param>
/// <param name="Busy">The documents left out, as they had a run that had not ended, or their dataset was being embedded again.</param>
/// <param name="Removed">
/// The documents whose records were removed before the runs started, as search must not show them: every record of a
/// document that no longer exists, and the records of a generation other than the active one of a document without a run
/// (D-R1-06).
/// </param>
public sealed record SearchRebuildResult(int Datasets, int Documents, int Busy, int Removed);

/// <summary>What a re-embedding did, as its operation's result.</summary>
/// <param name="Model">The dataset's model now.</param>
/// <param name="Dimensions">The width of its vectors.</param>
/// <param name="Documents">The documents embedded again.</param>
public sealed record ReembedResult(string Model, int Dimensions, int Documents);

/// <summary>The kinds of the maintenance operations, as their operations name them.</summary>
public static class SearchOperationKinds
{
    /// <summary>A migration between stores.</summary>
    public const string Migrate = "search.migrate";

    /// <summary>A migration of the schema of the store the hosts use (C7.2).</summary>
    public const string MigrateSchema = "search.migrate_schema";

    /// <summary>A comparison of two stores.</summary>
    public const string Verify = "search.verify";

    /// <summary>A rebuild of the index.</summary>
    public const string Rebuild = "search.rebuild";

    /// <summary>A re-embedding of a dataset.</summary>
    public const string Reembed = "dataset.reembed";

    /// <summary>A migration of the blob store into another.</summary>
    public const string MigrateStorage = "storage.migrate";
}

/// <summary>The stable codes of the maintenance errors.</summary>
public static class SearchMaintenanceErrorCodes
{
    /// <summary>No enabled plugin registers a search store under the key given.</summary>
    public const string UnknownTarget = "search.unknown_target";

    /// <summary>The store given is the one the hosts use.</summary>
    public const string SameStore = "search.same_store";

    /// <summary>The request is not valid.</summary>
    public const string Invalid = "search.invalid";

    /// <summary>No enabled plugin registers a blob store under the key given.</summary>
    public const string StorageUnknownTarget = "storage.unknown_target";

    /// <summary>The blob store given is the one the hosts use.</summary>
    public const string StorageSameStore = "storage.same_store";

    /// <summary>The dataset is being embedded again: its documents are not parsed meanwhile.</summary>
    public const string Reembedding = "ingestion.reembedding";

    /// <summary>A document of the dataset has a run that has not ended, so the dataset cannot be embedded again yet.</summary>
    public const string Busy = "ingestion.dataset_busy";
}

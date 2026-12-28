using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Operations;

/// <summary>What a limit of a tenant limits (FR-ADM-007; L02, section 8; C3.5): knowledge, each measured as a state.</summary>
public enum QuotaKind
{
    /// <summary>The bytes of the tenant's stored content.</summary>
    Storage = 0,

    /// <summary>The documents of the tenant's datasets.</summary>
    Documents = 1,

    /// <summary>The chunks of the documents' active generations.</summary>
    Chunks = 2,

    /// <summary>The tenant's datasets.</summary>
    Datasets = 3,

    /// <summary>The tenant's memories.</summary>
    Memories = 4,

    /// <summary>The ingestion runs queued or running at once.</summary>
    ConcurrentIngestion = 5,
}

/// <summary>Where new work is admitted against the quotas (design document 07, section 6).</summary>
public enum QuotaAdmissionPoint
{
    /// <summary>An upload of content: storage and documents.</summary>
    Upload = 0,

    /// <summary>The start of an ingestion run: concurrent ingestion and chunks.</summary>
    IngestionStart = 1,

    /// <summary>The creation of a dataset: datasets.</summary>
    DatasetCreate = 2,

    /// <summary>The creation of a memory: memories.</summary>
    MemoryCreate = 3,
}

/// <summary>What new work adds, where it is known before the work starts.</summary>
/// <param name="StorageBytes">The bytes an upload adds, as far as its request says; 0 when unknown.</param>
/// <param name="Documents">The documents an upload adds; 0 when unknown.</param>
public sealed record QuotaDemand(long StorageBytes = 0, long Documents = 0)
{
    /// <summary>Nothing known in advance: the work is refused only once a hard limit is reached.</summary>
    public static QuotaDemand None { get; } = new();
}

/// <summary>
/// The limits of tenants (FR-ADM-007; design document 07, section 6; C3.5): limits per tenant with a soft-warning and a
/// hard-stop threshold, each measured as a state, and the admission of new work against them.
/// The Platform module implements it; a host without it admits everything.
/// </summary>
public interface IQuotaService
{
    /// <summary>
    /// Admits new work at the point given, or refuses it with <see cref="QuotaErrorCodes.Exceeded"/> when a quota the
    /// point checks is at its hard limit or the demand would pass it.
    /// </summary>
    Task<Result> AdmitAsync(TenantId workspace, QuotaAdmissionPoint point, QuotaDemand? demand, CancellationToken cancellationToken);

    /// <summary>Every quota of the tenant: its use, its limits and where it stands.</summary>
    Task<TenantQuotasResponse> GetAsync(TenantId tenant, CancellationToken cancellationToken);
}

/// <summary>
/// Measures a quota whose use is a state rather than a period's count: storage and documents (the Knowledge module) and
/// concurrent runs (the Agents module). It reads in the workspace's own scope.
/// </summary>
public interface IQuotaMeasure
{
    /// <summary>The kinds it measures.</summary>
    IReadOnlyCollection<QuotaKind> Kinds { get; }

    /// <summary>The workspace's current use of the kind.</summary>
    Task<long> MeasureAsync(TenantId workspace, QuotaKind kind, CancellationToken cancellationToken);
}

/// <summary>A quota as the workspace and the administration see it.</summary>
/// <param name="Kind">The kind: <c>storage</c>, <c>documents</c>, <c>pagesPerMonth</c>, <c>tokensPerMonth</c> or <c>concurrentRuns</c>.</param>
/// <param name="Used">The current use: bytes, documents, pages, tokens or runs.</param>
/// <param name="SoftLimit">Where a warning is given, if anywhere.</param>
/// <param name="HardLimit">Where new work is refused, if anywhere.</param>
/// <param name="PeriodStart">The first day of the counted period, for a monthly quota.</param>
/// <param name="State"><c>ok</c>, <c>warning</c> (at or past the soft limit) or <c>exceeded</c> (at or past the hard limit).</param>
/// <param name="Overridden">Whether the workspace has limits of its own, rather than the platform's defaults.</param>
public sealed record QuotaResponse(string Kind, long Used, long? SoftLimit, long? HardLimit, DateOnly? PeriodStart, string State, bool Overridden);

/// <summary>The limits of a tenant, with what it uses of each.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Quotas">One per kind.</param>
public sealed record TenantQuotasResponse(TenantId Tenant, IReadOnlyList<QuotaResponse> Quotas);

/// <summary>The limit in effect for one kind of a tenant (L09, section 7).</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Value">The limit; null when there is none.</param>
/// <param name="Stored">True when the tenant has a row of its own in <c>quotas</c>; false when the defaults apply.</param>
public sealed record TenantLimit(QuotaKind Kind, long? Value, bool Stored);

/// <summary>
/// The limits of tenants (L09, section 7; C6.5): a tenant's own, from <c>quotas</c>, else the defaults of the
/// deployment's configuration (<c>Prism:Rag:Limits</c>), else the platform's runtime setting of the kind.
/// </summary>
public interface ITenantLimits
{
    /// <summary>The limit in effect for one kind.</summary>
    Task<TenantLimit> GetAsync(TenantId tenant, QuotaKind kind, CancellationToken cancellationToken);

    /// <summary>The limit in effect for every kind, in the order of <see cref="QuotaKinds.All"/>.</summary>
    Task<IReadOnlyList<TenantLimit>> ListAsync(TenantId tenant, CancellationToken cancellationToken);
}

/// <summary>
/// A tenant's own limits, as <c>PUT /admin/tenants/{tenant}/limits</c> replaces them: a kind given is stored as the
/// tenant's limit; a kind left out has no row, so the defaults apply to it.
/// </summary>
/// <param name="Documents">The documents of its datasets.</param>
/// <param name="StorageBytes">The bytes of its stored content.</param>
/// <param name="Chunks">The chunks of its documents' active generations.</param>
/// <param name="ConcurrentIngestion">The ingestion runs queued or running at once.</param>
/// <param name="Datasets">Its datasets.</param>
/// <param name="Memories">Its memories.</param>
public sealed record SetTenantLimitsRequest(long? Documents = null, long? StorageBytes = null, long? Chunks = null, long? ConcurrentIngestion = null, long? Datasets = null, long? Memories = null)
{
    /// <summary>The limit the request gives a kind, if any.</summary>
    public long? ValueOf(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => StorageBytes,
        QuotaKind.Documents => Documents,
        QuotaKind.Chunks => Chunks,
        QuotaKind.Datasets => Datasets,
        QuotaKind.Memories => Memories,
        _ => ConcurrentIngestion,
    };
}

/// <summary>The limits of one quota of a workspace; both null to go back to the platform's defaults.</summary>
/// <param name="SoftLimit">Where a warning is given; null for the default share of the hard limit.</param>
/// <param name="HardLimit">Where new work is refused; null for none.</param>
public sealed record SetQuotaRequest(long? SoftLimit, long? HardLimit);

/// <summary>The names of the quota kinds on the wire.</summary>
public static class QuotaKinds
{
    /// <summary>Every kind, in order.</summary>
    public static IReadOnlyList<QuotaKind> All { get; } = [QuotaKind.Storage, QuotaKind.Documents, QuotaKind.Chunks, QuotaKind.Datasets, QuotaKind.Memories, QuotaKind.ConcurrentIngestion];

    /// <summary>The wire name of a kind.</summary>
    public static string Name(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => "storage",
        QuotaKind.Documents => "documents",
        QuotaKind.Chunks => "chunks",
        QuotaKind.Datasets => "datasets",
        QuotaKind.Memories => "memories",
        _ => "concurrentIngestion",
    };

    /// <summary>The kind of a wire name, case ignored.</summary>
    public static bool TryParse(string? name, out QuotaKind kind)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(Name(candidate), name, StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }

    /// <summary>The kinds an admission point checks.</summary>
    public static IReadOnlyList<QuotaKind> CheckedAt(QuotaAdmissionPoint point) => point switch
    {
        QuotaAdmissionPoint.Upload => [QuotaKind.Storage, QuotaKind.Documents],
        QuotaAdmissionPoint.IngestionStart => [QuotaKind.ConcurrentIngestion, QuotaKind.Chunks],
        QuotaAdmissionPoint.DatasetCreate => [QuotaKind.Datasets],
        _ => [QuotaKind.Memories],
    };
}

/// <summary>The platform's defaults for the quotas of every workspace; 0 is no limit.</summary>
public static class QuotaSettings
{
    /// <summary>The default hard limit of storage, in bytes.</summary>
    public static readonly SettingKey<long> StorageBytes = Limit("quota.default_storage_bytes", "bytes of stored content");

    /// <summary>The default hard limit of documents.</summary>
    public static readonly SettingKey<long> Documents = Limit("quota.default_documents", "documents");

    /// <summary>The default hard limit of chunks.</summary>
    public static readonly SettingKey<long> Chunks = Limit("quota.default_chunks", "chunks");

    /// <summary>The default hard limit of datasets.</summary>
    public static readonly SettingKey<long> Datasets = Limit("quota.default_datasets", "datasets");

    /// <summary>The default hard limit of memories.</summary>
    public static readonly SettingKey<long> Memories = Limit("quota.default_memories", "memories");

    /// <summary>The default hard limit of concurrent ingestion runs.</summary>
    public static readonly SettingKey<long> ConcurrentIngestion = Limit("quota.default_concurrent_ingestion", "ingestion runs queued or running at once");

    /// <summary>The share of the hard limit at which a warning is given, where a workspace sets no soft limit of its own.</summary>
    public static readonly SettingKey<int> SoftWarningPercent = new(
        "quota.soft_warning_percent",
        80,
        SettingScope.Platform,
        "The percentage of a quota's hard limit at which the workspace is warned, unless it has a soft limit of its own.",
        value => value is >= 1 and <= 100 ? null : "Choose a percentage between 1 and 100.");

    /// <summary>Every quota setting.</summary>
    public static IReadOnlyList<ISettingKey> All { get; } = [StorageBytes, Documents, Chunks, Datasets, Memories, ConcurrentIngestion, SoftWarningPercent];

    /// <summary>The default hard limit setting of a kind.</summary>
    public static SettingKey<long> DefaultFor(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => StorageBytes,
        QuotaKind.Documents => Documents,
        QuotaKind.Chunks => Chunks,
        QuotaKind.Datasets => Datasets,
        QuotaKind.Memories => Memories,
        _ => ConcurrentIngestion,
    };

    private static SettingKey<long> Limit(string name, string what) => new(
        name,
        0,
        SettingScope.Platform,
        $"The hard limit of {what} of a workspace that has no limit of its own; 0 for none.",
        value => value >= 0 ? null : "A limit is 0 (none) or more.");
}

/// <summary>The stable codes of the quota errors.</summary>
public static class QuotaErrorCodes
{
    /// <summary>A quota of the workspace is at its hard limit: no new work of this kind until it is raised or a new period starts.</summary>
    public const string Exceeded = "quota.exceeded";

    /// <summary>No quota has this kind.</summary>
    public const string UnknownKind = "quota.unknown_kind";

    /// <summary>The limits are not valid: negative, or a soft limit above the hard one.</summary>
    public const string Invalid = "quota.invalid";
}

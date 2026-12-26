using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Operations;

/// <summary>What a quota of a workspace limits (FR-ADM-007).</summary>
public enum QuotaKind
{
    /// <summary>The bytes of the workspace's stored content.</summary>
    Storage = 0,

    /// <summary>The documents of the workspace's datasets.</summary>
    Documents = 1,

    /// <summary>The pages parsed in the calendar month (UTC).</summary>
    PagesPerMonth = 2,

    /// <summary>The model tokens, sent and received, in the calendar month (UTC).</summary>
    TokensPerMonth = 3,

    /// <summary>The runs queued or running at once.</summary>
    ConcurrentRuns = 4,
}

/// <summary>Where new work is admitted against the quotas (design document 07, section 6).</summary>
public enum QuotaAdmissionPoint
{
    /// <summary>An upload of content: storage and documents.</summary>
    Upload = 0,

    /// <summary>The start of an ingestion run: pages per month.</summary>
    IngestionStart = 1,

    /// <summary>The start of an agent or workflow run: concurrent runs and tokens per month.</summary>
    RunStart = 2,

    /// <summary>The start of a chat completion: tokens per month.</summary>
    CompletionStart = 3,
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
/// The quotas of workspaces (FR-ADM-007; design document 07, section 6): limits per workspace with a soft-warning and a
/// hard-stop threshold, period counters that usage and ingestion add to, and the admission of new work against them.
/// The Platform module implements it; a host without it admits everything.
/// </summary>
public interface IQuotaService
{
    /// <summary>
    /// Admits new work at the point given, or refuses it with <see cref="QuotaErrorCodes.Exceeded"/> when a quota the
    /// point checks is at its hard limit or the demand would pass it.
    /// </summary>
    Task<Result> AdmitAsync(WorkspaceId workspace, QuotaAdmissionPoint point, QuotaDemand? demand, CancellationToken cancellationToken);

    /// <summary>Adds to a period counter (pages or tokens per month); a counter that passes its soft limit warns once a period.</summary>
    Task RecordAsync(WorkspaceId workspace, QuotaKind kind, long amount, CancellationToken cancellationToken);

    /// <summary>Every quota of the workspace: its use, its limits and where it stands.</summary>
    Task<WorkspaceQuotasResponse> GetAsync(WorkspaceId workspace, CancellationToken cancellationToken);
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
    Task<long> MeasureAsync(WorkspaceId workspace, QuotaKind kind, CancellationToken cancellationToken);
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

/// <summary>The quotas of a workspace.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Quotas">One per kind.</param>
public sealed record WorkspaceQuotasResponse(WorkspaceId Workspace, IReadOnlyList<QuotaResponse> Quotas);

/// <summary>The limits of one quota of a workspace; both null to go back to the platform's defaults.</summary>
/// <param name="SoftLimit">Where a warning is given; null for the default share of the hard limit.</param>
/// <param name="HardLimit">Where new work is refused; null for none.</param>
public sealed record SetQuotaRequest(long? SoftLimit, long? HardLimit);

/// <summary>The names of the quota kinds on the wire.</summary>
public static class QuotaKinds
{
    /// <summary>Every kind, in order.</summary>
    public static IReadOnlyList<QuotaKind> All { get; } = [QuotaKind.Storage, QuotaKind.Documents, QuotaKind.PagesPerMonth, QuotaKind.TokensPerMonth, QuotaKind.ConcurrentRuns];

    /// <summary>The wire name of a kind.</summary>
    public static string Name(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => "storage",
        QuotaKind.Documents => "documents",
        QuotaKind.PagesPerMonth => "pagesPerMonth",
        QuotaKind.TokensPerMonth => "tokensPerMonth",
        _ => "concurrentRuns",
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

    /// <summary>Whether the kind is counted per calendar month.</summary>
    public static bool IsMonthly(QuotaKind kind) => kind is QuotaKind.PagesPerMonth or QuotaKind.TokensPerMonth;

    /// <summary>The kinds an admission point checks.</summary>
    public static IReadOnlyList<QuotaKind> CheckedAt(QuotaAdmissionPoint point) => point switch
    {
        QuotaAdmissionPoint.Upload => [QuotaKind.Storage, QuotaKind.Documents],
        QuotaAdmissionPoint.IngestionStart => [QuotaKind.PagesPerMonth],
        QuotaAdmissionPoint.RunStart => [QuotaKind.ConcurrentRuns, QuotaKind.TokensPerMonth],
        _ => [QuotaKind.TokensPerMonth],
    };
}

/// <summary>The platform's defaults for the quotas of every workspace; 0 is no limit.</summary>
public static class QuotaSettings
{
    /// <summary>The default hard limit of storage, in bytes.</summary>
    public static readonly SettingKey<long> StorageBytes = Limit("quota.default_storage_bytes", "bytes of stored content");

    /// <summary>The default hard limit of documents.</summary>
    public static readonly SettingKey<long> Documents = Limit("quota.default_documents", "documents");

    /// <summary>The default hard limit of pages parsed a month.</summary>
    public static readonly SettingKey<long> PagesPerMonth = Limit("quota.default_pages_per_month", "pages parsed in a calendar month");

    /// <summary>The default hard limit of tokens a month.</summary>
    public static readonly SettingKey<long> TokensPerMonth = Limit("quota.default_tokens_per_month", "model tokens in a calendar month");

    /// <summary>The default hard limit of concurrent runs.</summary>
    public static readonly SettingKey<long> ConcurrentRuns = Limit("quota.default_concurrent_runs", "runs queued or running at once");

    /// <summary>The share of the hard limit at which a warning is given, where a workspace sets no soft limit of its own.</summary>
    public static readonly SettingKey<int> SoftWarningPercent = new(
        "quota.soft_warning_percent",
        80,
        SettingScope.Platform,
        "The percentage of a quota's hard limit at which the workspace is warned, unless it has a soft limit of its own.",
        value => value is >= 1 and <= 100 ? null : "Choose a percentage between 1 and 100.");

    /// <summary>Every quota setting.</summary>
    public static IReadOnlyList<ISettingKey> All { get; } = [StorageBytes, Documents, PagesPerMonth, TokensPerMonth, ConcurrentRuns, SoftWarningPercent];

    /// <summary>The default hard limit setting of a kind.</summary>
    public static SettingKey<long> DefaultFor(QuotaKind kind) => kind switch
    {
        QuotaKind.Storage => StorageBytes,
        QuotaKind.Documents => Documents,
        QuotaKind.PagesPerMonth => PagesPerMonth,
        QuotaKind.TokensPerMonth => TokensPerMonth,
        _ => ConcurrentRuns,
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

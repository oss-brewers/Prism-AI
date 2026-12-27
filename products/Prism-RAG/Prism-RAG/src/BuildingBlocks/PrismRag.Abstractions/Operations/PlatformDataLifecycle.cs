using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Operations;

/// <summary>
/// What a retention period applies to (FR-ADM-012; design document 02, section 11): the knowledge side's, since the
/// conversations, runs, deleted experience resources and the audit log left (C3.3, C3.5, C3.7).
/// </summary>
public enum RetentionCategory
{
    /// <summary>The messages of ingestion runs.</summary>
    Logs = 0,

    /// <summary>Temporary blobs: upload parts, staging copies and stage hand-offs.</summary>
    TemporaryBlobs = 1,
}

/// <summary>
/// The retention policy (FR-ADM-012): one runtime setting per category, set for the platform and overridden by a
/// tenant.
/// </summary>
public static class RetentionPolicy
{
    /// <summary>Days the messages of ingestion runs are kept (FR-DS-014), under the name the ingestion log's setting always had.</summary>
    public static readonly SettingKey<int> LogsDays = new(
        "ingestion.log_retention_days",
        30,
        SettingScope.Both,
        "How many days the messages of ingestion runs are kept.",
        value => value is >= 1 and <= 3650 ? null : "Keep the messages for between 1 and 3650 days.");

    /// <summary>Hours a temporary blob is kept after it was last written.</summary>
    public static readonly SettingKey<int> TemporaryBlobHours = new(
        "retention.temporary_blob_hours",
        24,
        SettingScope.Both,
        "How many hours a temporary file (an upload part, a staging copy) is kept after it was written.",
        value => value is >= 1 and <= 8760 ? null : "Keep temporary files for between 1 and 8760 hours.");

    /// <summary>Every category, in order.</summary>
    public static IReadOnlyList<RetentionCategory> Categories { get; } = [RetentionCategory.Logs, RetentionCategory.TemporaryBlobs];

    /// <summary>Every retention setting.</summary>
    public static IReadOnlyList<ISettingKey> All { get; } = [LogsDays, TemporaryBlobHours];

    /// <summary>The setting of a category.</summary>
    public static SettingKey<int> SettingOf(RetentionCategory category) => category == RetentionCategory.TemporaryBlobs ? TemporaryBlobHours : LogsDays;

    /// <summary>The unit of a category's value: <c>days</c> or <c>hours</c>.</summary>
    public static string UnitOf(RetentionCategory category) => category == RetentionCategory.TemporaryBlobs ? "hours" : "days";

    /// <summary>The wire name of a category.</summary>
    public static string NameOf(RetentionCategory category) => category == RetentionCategory.TemporaryBlobs ? "temporaryBlobs" : "logs";

    /// <summary>The category of a wire name, case ignored.</summary>
    public static bool TryParse(string? name, out RetentionCategory category)
    {
        foreach (var candidate in Categories)
        {
            if (string.Equals(NameOf(candidate), name, StringComparison.OrdinalIgnoreCase))
            {
                category = candidate;
                return true;
            }
        }

        category = default;
        return false;
    }

    /// <summary>
    /// The moment before which a category's data goes, for a value of its setting at the time given; null when the value
    /// keeps the data for ever. Days and hours count back from the moment; a soft-deleted period of 0 removes at once.
    /// </summary>
    public static DateTimeOffset? CutoffOf(RetentionCategory category, int value, DateTimeOffset now) => category switch
    {
        _ when value <= 0 => null,
        RetentionCategory.TemporaryBlobs => now.AddHours(-value),
        _ => now.AddDays(-value),
    };
}

/// <summary>
/// Removes a module's data of one retention category past its period (FR-ADM-012). The Platform module's retention job
/// asks each purger, on the scheduler role, which workspaces may have data older than the shortest period any workspace
/// may set, and has it purge each in that workspace's own scope with the workspace's period.
/// </summary>
public interface IRetentionPurger
{
    /// <summary>The category it purges.</summary>
    RetentionCategory Category { get; }

    /// <summary>A name for the logs and the report.</summary>
    string Name { get; }

    /// <summary>The workspaces with data of the category older than the moment given; it reads across workspaces.</summary>
    Task<IReadOnlyList<WorkspaceId>> WorkspacesWithDataBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken);

    /// <summary>Removes the workspace's data of the category older than the moment given, in the workspace's scope; how many items went.</summary>
    Task<int> PurgeAsync(WorkspaceId workspace, DateTimeOffset before, CancellationToken cancellationToken);
}

/// <summary>A retention setting as a workspace sees it.</summary>
/// <param name="Category">The category's wire name.</param>
/// <param name="Setting">The setting's name.</param>
/// <param name="Unit"><c>days</c>, <c>hours</c> or <c>months</c>.</param>
/// <param name="Value">The value in effect for the workspace.</param>
/// <param name="PlatformValue">The platform's value, which applies unless the workspace sets its own.</param>
/// <param name="Overridden">Whether the workspace sets its own.</param>
/// <param name="WorkspaceMayOverride">Whether a workspace may set its own; the audit log's retention is the platform's alone.</param>
/// <param name="Description">What the setting governs.</param>
public sealed record RetentionSettingResponse(string Category, string Setting, string Unit, int Value, int PlatformValue, bool Overridden, bool WorkspaceMayOverride, string Description);

/// <summary>A workspace's own retention period for a category; null goes back to the platform's.</summary>
/// <param name="Value">The period in the category's unit, or null.</param>
public sealed record SetRetentionRequest(int? Value);

/// <summary>What one pass of the retention job removed.</summary>
/// <param name="Purger">The purger, or <c>audit</c> for the audit log's partitions.</param>
/// <param name="Category">The category's wire name.</param>
/// <param name="Removed">How many items went.</param>
public sealed record RetentionPassLine(string Purger, string Category, int Removed);

/// <summary>What a workspace's data can be deleted as (NFR-PRIV-003).</summary>
public enum DeletionTargetKind
{
    /// <summary>A document of a dataset.</summary>
    Document = 0,

    /// <summary>A dataset.</summary>
    Dataset = 1,

    /// <summary>A whole workspace.</summary>
    Workspace = 2,
}

/// <summary>Something deleted whose derived data should be gone: a document, a dataset or a workspace.</summary>
/// <param name="Kind">What it was.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Id">Its id as the API writes it (<c>doc_…</c>, <c>ds_…</c>), or the workspace's.</param>
/// <param name="Value">The id's value.</param>
/// <param name="Dataset">The dataset a document was in, when known: where its index records were.</param>
public sealed record DeletionTarget(DeletionTargetKind Kind, WorkspaceId Workspace, string Id, Guid Value, Guid? Dataset = null);

/// <summary>Derived data of a deleted thing that is still there.</summary>
/// <param name="Store">Where: <c>database</c>, <c>index</c>, <c>blobs</c> or a module's own store.</param>
/// <param name="Location">What holds it: a table and column, a collection, a prefix.</param>
/// <param name="Count">How many items.</param>
public sealed record DeletionRemnant(string Store, string Location, long Count);

/// <summary>
/// Looks for what a module keeps of a deleted thing outside the database's tables, such as index records (NFR-PRIV-003).
/// The deletion completeness checker of the Platform module asks every probe as well as the tables and the blob store.
/// </summary>
public interface IDeletionProbe
{
    /// <summary>A name for the report.</summary>
    string Name { get; }

    /// <summary>What remains of the target; empty when nothing does.</summary>
    Task<IReadOnlyList<DeletionRemnant>> FindAsync(DeletionTarget target, CancellationToken cancellationToken);
}

/// <summary>The report of a deletion check.</summary>
/// <param name="Kind"><c>document</c>, <c>dataset</c> or <c>workspace</c>.</param>
/// <param name="Id">What was checked.</param>
/// <param name="Workspace">Its workspace.</param>
/// <param name="Complete">True when nothing remains.</param>
/// <param name="Remnants">What remains.</param>
/// <param name="Checked">The stores looked in.</param>
/// <param name="CheckedAt">When.</param>
public sealed record DeletionReportResponse(string Kind, string Id, WorkspaceId Workspace, bool Complete, IReadOnlyList<DeletionRemnant> Remnants, IReadOnlyList<string> Checked, DateTimeOffset CheckedAt);

/// <summary>Where a workspace export writes (NFR-PRIV-004): files of the archive by their path.</summary>
public interface IWorkspaceExportWriter
{
    /// <summary>Writes a value as an indented JSON file at the path.</summary>
    Task WriteJsonAsync(string path, object value, CancellationToken cancellationToken);

    /// <summary>Writes values as JSON lines at the path, one value a line.</summary>
    Task WriteJsonLinesAsync(string path, IAsyncEnumerable<object> values, CancellationToken cancellationToken);

    /// <summary>Copies content into the archive at the path.</summary>
    Task WriteFileAsync(string path, Stream content, CancellationToken cancellationToken);
}

/// <summary>
/// A module's part of a workspace export (NFR-PRIV-004): it writes its section of the archive under its own folder,
/// in the workspace's scope, and never a secret: credentials, keys and tokens are named, never written.
/// </summary>
public interface IWorkspaceExportContributor
{
    /// <summary>The section: the archive's folder it writes under, such as <c>datasets</c>.</summary>
    string Section { get; }

    /// <summary>Writes the section; answers how many items it wrote.</summary>
    Task<int> ExportAsync(WorkspaceId workspace, IWorkspaceExportWriter writer, CancellationToken cancellationToken);
}

/// <summary>A workspace export as it is followed: its operation and, once done, its download.</summary>
/// <param name="OperationId">The operation to follow at <c>/api/v1/operations/{id}</c>.</param>
/// <param name="Status"><c>running</c>, <c>succeeded</c>, <c>failed</c> or <c>expired</c>.</param>
/// <param name="DownloadPath">The path of the API the archive is downloaded from until it expires; null before it is ready and after.</param>
/// <param name="ExpiresAt">When the download stops working.</param>
/// <param name="SizeBytes">The archive's size, once ready.</param>
/// <param name="Sections">The items each section holds, once ready.</param>
/// <param name="CreatedAt">When it was asked for.</param>
public sealed record WorkspaceExportResponse(Guid OperationId, string Status, string? DownloadPath, DateTimeOffset? ExpiresAt, long? SizeBytes, IReadOnlyDictionary<string, int>? Sections, DateTimeOffset CreatedAt);

/// <summary>The stable codes of the data lifecycle errors.</summary>
public static class DataLifecycleErrorCodes
{
    /// <summary>No retention category has this name.</summary>
    public const string UnknownCategory = "retention.unknown_category";

    /// <summary>The category's retention is the platform's alone.</summary>
    public const string PlatformOnly = "retention.platform_only";

    /// <summary>No export with this id exists in the workspace.</summary>
    public const string ExportNotFound = "export.not_found";

    /// <summary>The export's download has expired; ask for a new export.</summary>
    public const string ExportExpired = "export.expired";

    /// <summary>The export has not finished yet.</summary>
    public const string ExportNotReady = "export.not_ready";

    /// <summary>The kind of a deletion check is not <c>document</c>, <c>dataset</c> or <c>workspace</c>, or its id does not parse.</summary>
    public const string InvalidTarget = "deletion.invalid_target";
}

/// <summary>
/// Removes what a module keeps of a deleted workspace outside its tables: the index records of its datasets and
/// memories, by their scope. The workspace's deletion job (WP-9.1) runs every registered eraser before it removes the
/// workspace's blobs by their prefix and its rows by <c>workspace_id</c> (design document 02, section 11).
/// </summary>
public interface IWorkspaceDataEraser
{
    /// <summary>A name for the logs and the audit record.</summary>
    string Name { get; }

    /// <summary>
    /// Removes what the module keeps of the workspace outside its rows, in a system scope; the rows are still there to
    /// read. It can run again after a failure, so it removes what is left and does not fail on what is gone.
    /// </summary>
    Task EraseAsync(WorkspaceId workspace, CancellationToken cancellationToken);
}

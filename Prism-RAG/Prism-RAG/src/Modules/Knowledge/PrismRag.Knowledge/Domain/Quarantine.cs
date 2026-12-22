using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// An upload a content scanner flagged (FR-FILE-008, WP-9.10): its content kept under the workspace's quarantine, never a
/// document's or a file's, and this record of it. Rows are written by <c>ContentScanning</c> as the upload is refused, and
/// removed with their content once the retention has passed.
/// </summary>
internal sealed class QuarantinedUpload : IWorkspaceOwned
{
    /// <summary>The longest name of a threat.</summary>
    public const int MaximumThreatLength = 500;

    private QuarantinedUpload()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public string MediaType { get; private set; } = string.Empty;

    public string Sha256 { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string Threat { get; private set; } = string.Empty;

    public string? Scanner { get; private set; }

    /// <summary><c>upload</c>, <c>file</c>, <c>import</c> or <c>connector</c>.</summary>
    public string Source { get; private set; } = string.Empty;

    public UserId? UploadedBy { get; private set; }

    /// <summary>Where the content is kept, under <c>ws/{workspace}/quarantine/</c>.</summary>
    public string StorageKey { get; private set; } = string.Empty;

    public DateTimeOffset QuarantinedAt { get; private set; }
}

using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Storage.Gcs;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:storage.gcs</c> and
/// <c>Prism:Rag:Plugins:BlobStore:Options</c>.
/// </summary>
public sealed class GcsBlobOptions
{
    /// <summary>The bucket the blobs are kept in.</summary>
    [Required]
    public string Bucket { get; set; } = string.Empty;

    /// <summary>
    /// A service account key file. Empty to use the application default credentials of the environment (the
    /// workload identity or the instance's service account), which sign read URLs through the IAM API.
    /// </summary>
    public string? CredentialsFile { get; set; }

    /// <summary>The address of the JSON API, such as an emulator's <c>http://gcs:4443/storage/v1/</c>. Empty for Google's.</summary>
    public Uri? BaseUri { get; set; }

    /// <summary>Sends no credentials, for an emulator. Read URLs are then not signed.</summary>
    public bool Unauthenticated { get; set; }

    /// <summary>A prefix put before every key, so that one bucket can serve several deployments.</summary>
    public string? Prefix { get; set; }

    /// <summary>The size of each chunk of a resumable upload, in MiB: the memory one upload holds.</summary>
    [Range(1, 512)]
    public int ChunkSizeMegabytes { get; set; } = 8;

    /// <summary>Creates the bucket when it does not exist, in <see cref="ProjectId"/>. Off by default.</summary>
    public bool CreateBucket { get; set; }

    /// <summary>The project a bucket is created in.</summary>
    public string? ProjectId { get; set; }
}

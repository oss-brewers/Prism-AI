using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Storage.S3;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:storage.s3</c> and
/// <c>Prism:Rag:Plugins:BlobStore:Options</c>.
/// </summary>
public sealed class S3BlobOptions
{
    /// <summary>The bucket the blobs are kept in.</summary>
    [Required]
    public string Bucket { get; set; } = string.Empty;

    /// <summary>
    /// The address of an S3-compatible server, such as <c>http://objectstore:9000</c>. Empty for Amazon S3 itself,
    /// which is then reached in <see cref="Region"/>.
    /// </summary>
    public Uri? ServiceUrl { get; set; }

    /// <summary>The region of the bucket, which also signs requests to a compatible server.</summary>
    [Required]
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Addresses the bucket in the path (<c>host/bucket/key</c>) instead of the host name. Most compatible
    /// servers need it; it is on whenever <see cref="ServiceUrl"/> is set and this is not set to false.
    /// </summary>
    public bool? ForcePathStyle { get; set; }

    /// <summary>The access key id. Empty to use the credentials of the environment (an instance or pod role).</summary>
    public string? AccessKeyId { get; set; }

    /// <summary>The secret access key. <see cref="SecretAccessKeyFile"/> is preferred, so that the key is not in the environment.</summary>
    public string? SecretAccessKey { get; set; }

    /// <summary>A file that holds the secret access key, such as a mounted secret.</summary>
    public string? SecretAccessKeyFile { get; set; }

    /// <summary>A prefix put before every key, so that one bucket can serve several deployments.</summary>
    public string? Prefix { get; set; }

    /// <summary>
    /// The size of each part of a multipart upload, in MiB: the memory one upload holds. S3 asks for at least 5;
    /// an object of up to 10,000 parts can be written, so 16 MiB allows objects of 156 GiB.
    /// </summary>
    [Range(5, 512)]
    public int PartSizeMegabytes { get; set; } = 16;

    /// <summary>Creates the bucket at start-up when it does not exist. Off by default: a bucket is normally made by its operator.</summary>
    public bool CreateBucket { get; set; }
}

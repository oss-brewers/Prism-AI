using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Storage.AzureBlob;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:storage.azure-blob</c> and
/// <c>Prism:Rag:Plugins:BlobStore:Options</c>. Either a connection string (an account key, or the local emulator) or
/// the account's address under a managed identity.
/// </summary>
public sealed class AzureBlobOptions
{
    /// <summary>The container the blobs are kept in.</summary>
    [Required]
    public string Container { get; set; } = string.Empty;

    /// <summary>A connection string of the storage account. <see cref="ConnectionStringFile"/> is preferred, so that the key is not in the environment.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>A file that holds the connection string, such as a mounted secret.</summary>
    public string? ConnectionStringFile { get; set; }

    /// <summary>
    /// The blob address of the account, such as <c>https://account.blob.core.windows.net</c>, reached with the
    /// identity of the host (a managed identity, a workload identity, or the developer's sign-in) when no
    /// connection string is given.
    /// </summary>
    public Uri? ServiceUri { get; set; }

    /// <summary>The client id of a user-assigned managed identity. Empty for the system-assigned one or the environment's.</summary>
    public string? ManagedIdentityClientId { get; set; }

    /// <summary>A prefix put before every key, so that one container can serve several deployments.</summary>
    public string? Prefix { get; set; }

    /// <summary>The size of each staged block, in MiB: the memory one upload holds.</summary>
    [Range(1, 4000)]
    public int BlockSizeMegabytes { get; set; } = 8;

    /// <summary>Creates the container when it does not exist. Off by default: a container is normally made by its operator.</summary>
    public bool CreateContainer { get; set; }
}

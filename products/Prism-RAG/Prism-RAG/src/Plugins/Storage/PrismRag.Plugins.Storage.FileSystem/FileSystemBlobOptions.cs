using System.ComponentModel.DataAnnotations;

namespace PrismRag.Plugins.Storage.FileSystem;

/// <summary>
/// The settings of the plugin, read from <c>Prism:Rag:Plugins:Catalogue:storage.filesystem</c> and
/// <c>Prism:Rag:Plugins:BlobStore:Options</c>.
/// </summary>
public sealed class FileSystemBlobOptions
{
    /// <summary>
    /// The directory the blobs are kept under. It is created when it does not exist. Every host that shares the
    /// blobs points at the same directory, on a shared volume when they run on more than one machine.
    /// </summary>
    [Required]
    public string Root { get; set; } = string.Empty;

    /// <summary>
    /// Whether a write is flushed to the disk before it counts as done, so that a power failure cannot lose a blob
    /// the caller was told was stored. On by default; off trades that for speed.
    /// </summary>
    public bool FsyncOnWrite { get; set; } = true;
}

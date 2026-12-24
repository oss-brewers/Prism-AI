namespace Prism.Agents;

/// <summary>The limits of the file store, under <c>Prism:Agents:Files</c> (design 10, section 15; ART-3). A write that passes a limit is cut off
/// while it streams, and what it wrote is removed.</summary>
public sealed class FilesOptions
{
    /// <summary>The largest file, in bytes. Default: 64 MiB.</summary>
    public long MaxFileBytes { get; set; } = 64L * 1024 * 1024;

    /// <summary>The most bytes the files of one run may hold together. Default: 256 MiB.</summary>
    public long MaxRunBytes { get; set; } = 256L * 1024 * 1024;

    /// <summary>The most bytes the files of one tenant may hold together; no limit when null. Default: null.</summary>
    public long? MaxTenantBytes { get; set; }

    /// <summary>The largest part of a run's input that goes to a model, such as an image, in bytes: its bytes are held in memory for the request
    /// that carries them, so a larger part is refused before the run starts (design 04, section 9.2; AGT-11). Default: 20 MiB.</summary>
    public long MaxModelPartBytes { get; set; } = 20L * 1024 * 1024;

    /// <summary>The media types a file may have, such as <c>text/csv</c> or <c>image/*</c>; every type when empty. Default: empty.</summary>
    public IList<string> AllowedMediaTypes { get; set; } = [];

    /// <summary>Whether a run's input may carry a part by reference (<c>UriContent</c>), which the model's provider fetches, not Prism-Agents:
    /// a switch that widens, so a tenant's <c>TenantSettings.AllowUriInput</c> takes effect only when this is on too (design 04, section 9.2;
    /// design 09, section 2). Default: false.</summary>
    public bool AllowUriInput { get; set; }

    /// <summary>Whether a media type is allowed: listed exactly, or under a listed <c>type/*</c>, compared without case and without parameters.</summary>
    /// <param name="mediaType">The media type, such as <c>text/csv; charset=utf-8</c>.</param>
    /// <returns>True when it is allowed.</returns>
    public bool Allows(string mediaType)
    {
        ArgumentNullException.ThrowIfNull(mediaType);
        if (AllowedMediaTypes.Count == 0)
        {
            return true;
        }

        var bare = mediaType.Split(';', 2)[0].Trim();
        var slash = bare.IndexOf('/', StringComparison.Ordinal);
        return AllowedMediaTypes.Any(a => string.Equals(a, bare, StringComparison.OrdinalIgnoreCase)
            || (a.EndsWith("/*", StringComparison.Ordinal) && slash > 0 && string.Equals(a[..^2], bare[..slash], StringComparison.OrdinalIgnoreCase)));
    }
}

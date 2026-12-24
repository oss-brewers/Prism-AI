namespace Prism.Agents.Tools;

/// <summary>The settings of <c>http_fetch</c> as it is added (design 06, section 10): the hosts it may fetch from, the most it reads, and the
/// content types it returns. The outbound guard applies beneath them (design 06, section 8): an address that is not public is refused whatever
/// this list says, unless the deployment's guard allows its host.</summary>
public sealed class HttpFetchOptions
{
    /// <summary>The hosts the tool may fetch from: an exact name, compared without regard to case; <c>*.example.com</c> for every name under
    /// <c>example.com</c>; or <c>*</c> for every public host. Empty by default, which refuses every host: an agent that fetches says from where.</summary>
    public IList<string> AllowedHosts { get; } = [];

    /// <summary>The most bytes of a response the tool reads; what is beyond is cut and the result says so. Default: 1 MiB.</summary>
    public int MaxResponseBytes { get; set; } = 1024 * 1024;

    /// <summary>The media types the tool returns: exact, or <c>type/*</c>. Default: text, JSON and XML. A response of another type is refused,
    /// so that no binary reaches the model as text.</summary>
    public IList<string> AllowedContentTypes { get; } = ["text/*", "application/json", "application/xml", "application/xhtml+xml", "application/ld+json"];

    /// <summary>How long one call may take. Default: 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

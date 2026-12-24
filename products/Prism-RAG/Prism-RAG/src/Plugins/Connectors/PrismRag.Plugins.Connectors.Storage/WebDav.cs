using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Xml.Linq;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Storage;

/// <summary>
/// A WebDAV collection (FR-CON-010; plugin <c>connector.webdav</c>): its files and those of the collections under it,
/// found by <c>PROPFIND</c> one level at a time to a depth, and read with <c>GET</c>. It signs in with a user name and
/// password or a bearer token. A file's ETag is its version, or its time and size when the server gives none; a sync
/// lists the files in path order and resumes after the last path it gave.
/// </summary>
public sealed class WebDavConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    // One guarded client for the connector's calls; the host's factory owns its handler.
    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <summary>The connector's id.</summary>
    public const string Id = "webdav";

    private static readonly XNamespace _dav = "DAV:";

    private static readonly HttpMethod _propfind = new("PROPFIND");

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "WebDAV",
        AuthMethods = [ConnectorAuthMethod.Basic, ConnectorAuthMethod.ApiKey, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["url"],"properties":{
              "url":{"type":"string","maxLength":2000,"description":"The address of the collection."},
              "depth":{"type":"integer","minimum":0,"maximum":20,"description":"How many levels of collections under it are read; 10 when not given."},
              "scope":{"type":"object","properties":{"path":{"type":"string","description":"A link's narrower collection, relative to the address."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            var target = await TargetAsync(config, cancellationToken).ConfigureAwait(false);
            await PropfindAsync(target, target.Root, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        var files = await ListAsync(target, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(files.ToAsyncEnumerable(), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        foreach (var file in await ListAsync(target, cancellationToken).ConfigureAwait(false))
        {
            yield return file.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        var target = await TargetAsync(config, cancellationToken).ConfigureAwait(false);
        using var request = target.Request(HttpMethod.Get, new Uri(target.Root, item.ExternalId));
        return await ConnectorSupport.StreamAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The entries of a <c>multistatus</c> answer: each one's path, whether it is a collection, its ETag, time, size and type.</summary>
    public static IReadOnlyList<(string Path, bool Collection, string? ETag, DateTimeOffset? Modified, long? Length, string? MediaType)> Parse(string multistatus)
    {
        var root = XDocument.Parse(multistatus).Root ?? throw new PermanentPortException("The server's answer to PROPFIND is empty.");
        var entries = new List<(string, bool, string?, DateTimeOffset?, long?, string?)>();
        foreach (var response in root.Elements(_dav + "response"))
        {
            var href = response.Element(_dav + "href")?.Value;
            var prop = response.Elements(_dav + "propstat").Where(propstat => propstat.Element(_dav + "status")?.Value.Contains(" 200 ", StringComparison.Ordinal) ?? true)
                .Select(propstat => propstat.Element(_dav + "prop")).FirstOrDefault(found => found is not null);
            if (href is null || prop is null)
            {
                continue;
            }

            // A server-relative href ("/dav/a%20b/") parses as an absolute file URI on Unix, whose path keeps a different
            // escaping: only an http or https href is taken as absolute.
            var path = Uri.TryCreate(href, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" ? absolute.AbsolutePath : href;
            entries.Add((
                Uri.UnescapeDataString(path),
                prop.Element(_dav + "resourcetype")?.Element(_dav + "collection") is not null,
                prop.Element(_dav + "getetag")?.Value.Trim('"', ' ') is { Length: > 0 } etag ? etag.Replace("W/", string.Empty, StringComparison.Ordinal).Trim('"') : null,
                ConnectorSupport.Date(prop.Element(_dav + "getlastmodified")?.Value),
                long.TryParse(prop.Element(_dav + "getcontentlength")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var length) ? length : null,
                prop.Element(_dav + "getcontenttype")?.Value is { Length: > 0 } type ? type.Split(';')[0].Trim() : null));
        }

        return entries;
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        if (settings.Address("url") is null)
        {
            issues.Add(new("url", "Give the collection's http or https address."));
        }

        return issues;
    }

    private async Task<DavTarget> TargetAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var url = settings.Address("url")!;
        var root = new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
        if (settings.Scoped("path") is { } path)
        {
            root = new Uri(root, string.Join('/', path.Trim('/').Split('/').Select(Uri.EscapeDataString)) + "/");
        }

        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);
        var authorization = config.Credential?.Method switch
        {
            ConnectorAuthMethod.Basic when ConnectorSupport.Basic(secret) is { } basic => ConnectorSupport.BasicHeader(basic.User, basic.Password),
            ConnectorAuthMethod.ApiKey when secret is not null => "Bearer " + secret,
            _ => null,
        };
        return new DavTarget(_client.Value, root, Math.Clamp(settings.Number("depth", 10), 0, 20), authorization);
    }

    // Every file under the root to the depth, its id the path relative to the root, in path order.
    private async Task<List<SourceItem>> ListAsync(DavTarget target, CancellationToken cancellationToken)
    {
        var files = new List<SourceItem>();
        var pending = new Queue<(Uri Collection, int Depth)>([(target.Root, 0)]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var next))
        {
            foreach (var entry in await PropfindAsync(target, next.Collection, cancellationToken).ConfigureAwait(false))
            {
                var relative = entry.Path.StartsWith(Uri.UnescapeDataString(target.Root.AbsolutePath), StringComparison.Ordinal)
                    ? entry.Path[Uri.UnescapeDataString(target.Root.AbsolutePath).Length..]
                    : null;
                if (relative is null || relative.TrimEnd('/').Length == 0 || !seen.Add(relative.TrimEnd('/')))
                {
                    continue;
                }

                if (entry.Collection)
                {
                    if (next.Depth < target.Depth)
                    {
                        pending.Enqueue((new Uri(target.Root, string.Join('/', relative.TrimEnd('/').Split('/').Select(Uri.EscapeDataString)) + "/"), next.Depth + 1));
                    }

                    continue;
                }

                var version = entry.ETag ?? (entry.Modified is { } modified ? string.Create(CultureInfo.InvariantCulture, $"{modified.UtcTicks}:{entry.Length}") : null);
                files.Add(new SourceItem(new SourceItemRef(relative, version, entry.Modified), ConnectorSupport.NameOf(relative))
                {
                    Length = entry.Length,
                    MediaType = entry.MediaType is "application/octet-stream" ? null : entry.MediaType,
                    Path = ConnectorSupport.FolderOf(relative),
                    Url = new Uri(target.Root, string.Join('/', relative.Split('/').Select(Uri.EscapeDataString))),
                });
            }
        }

        files.Sort((left, right) => string.CompareOrdinal(left.Reference.ExternalId, right.Reference.ExternalId));
        return files;
    }

    private async Task<IReadOnlyList<(string Path, bool Collection, string? ETag, DateTimeOffset? Modified, long? Length, string? MediaType)>> PropfindAsync(DavTarget target, Uri collection, CancellationToken cancellationToken)
    {
        using var request = target.Request(_propfind, collection);
        request.Headers.TryAddWithoutValidation("Depth", "1");
        request.Content = new StringContent(
            """<?xml version="1.0" encoding="utf-8"?><d:propfind xmlns:d="DAV:"><d:prop><d:resourcetype/><d:getetag/><d:getlastmodified/><d:getcontentlength/><d:getcontenttype/></d:prop></d:propfind>""",
            Encoding.UTF8,
            "application/xml");
        return Parse(await ConnectorSupport.TextAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private sealed record DavTarget(HttpClient Client, Uri Root, int Depth, string? Authorization)
    {
        public HttpRequestMessage Request(HttpMethod method, Uri address)
        {
            var request = new HttpRequestMessage(method, address);
            if (Authorization is not null)
            {
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Authorization);
            }

            return request;
        }
    }
}

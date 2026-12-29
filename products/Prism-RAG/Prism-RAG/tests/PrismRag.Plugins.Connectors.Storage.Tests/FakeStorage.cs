using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using System.Xml.Linq;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Connectors.Storage.Tests;

/// <summary>
/// One store in memory that answers as S3, Azure Blob Storage, the Google Cloud Storage JSON API and WebDAV do, for the
/// connectors' conformance and unit tests: objects with their content, ETag, generation and time, pages of a set size,
/// a request that can be asked to wait (429), and a log of the requests it received.
/// </summary>
public sealed class FakeStorage : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly SortedDictionary<string, (string Content, int Generation, DateTimeOffset Modified)> _objects = new(StringComparer.Ordinal);
    private int _generation;

    public FakeStorage(string kind) => Kind = kind;

    /// <summary>Which protocol the store answers: s3, azure, gcs or webdav.</summary>
    public string Kind { get; }

    /// <summary>The most entries one page of a listing carries.</summary>
    public int PageSize { get; set; } = 2;

    /// <summary>When set, the next request is answered 429 with this wait.</summary>
    public TimeSpan? ThrottleNext { get; set; }

    /// <summary>When set, every request is answered with this status.</summary>
    public HttpStatusCode? FailWith { get; set; }

    /// <summary>The token the store's token endpoint gives, and the bearer it then asks for.</summary>
    public string? IssuedToken { get; private set; }

    /// <summary>The assertions the token endpoint received.</summary>
    public Collection<string> Assertions { get; } = [];

    /// <summary>The requests received, in order.</summary>
    public Collection<HttpRequestMessage> Requests { get; } = [];

    public DateTimeOffset Now { get; set; } = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public void Put(string key, string content)
    {
        lock (_gate)
        {
            Now = Now.AddSeconds(1);
            _objects[key] = (content, ++_generation, Now);
        }
    }

    public void Delete(string key)
    {
        lock (_gate)
        {
            _objects.Remove(key);
        }
    }

    /// <summary>A client over the store, as the guarded factory gives one.</summary>
    public IGuardedHttpClientFactory Clients() => new Factory(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
        {
            Requests.Add(request);
            if (ThrottleNext is { } wait)
            {
                ThrottleNext = null;
                var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
                return throttled;
            }

            if (FailWith is { } status)
            {
                return new HttpResponseMessage(status);
            }

            return Kind switch
            {
                "s3" => S3(request),
                "azure" => Azure(request),
                "gcs" => Gcs(request, body),
                _ => WebDav(request),
            };
        }
    }

    private static HttpResponseMessage Xml(XDocument document) => new(HttpStatusCode.OK) { Content = new StringContent(document.ToString(), Encoding.UTF8, "application/xml") };

    private static HttpResponseMessage Text(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "text/plain") };

    private HttpResponseMessage Get(string key) =>
        _objects.TryGetValue(key, out var found) ? Text(found.Content) : new HttpResponseMessage(HttpStatusCode.NotFound);

    // A page of the keys with the prefix, after a key, from a position.
    private (List<KeyValuePair<string, (string Content, int Generation, DateTimeOffset Modified)>> Page, int? Next) Page(string prefix, string? after, int from, int size)
    {
        var all = _objects.Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal) && (after is null || string.CompareOrdinal(entry.Key, after) > 0)).ToList();
        var page = all.Skip(from).Take(Math.Min(size, PageSize)).ToList();
        return (page, from + page.Count < all.Count ? from + page.Count : null);
    }

    private HttpResponseMessage S3(HttpRequestMessage request)
    {
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
        if (query["list-type"] != "2")
        {
            return Get(path["/bucket/".Length..]);
        }

        XNamespace ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        var from = int.Parse(query["continuation-token"] ?? "0", CultureInfo.InvariantCulture);
        var (page, next) = Page(query["prefix"] ?? string.Empty, query["start-after"], from, int.Parse(query["max-keys"] ?? "1000", CultureInfo.InvariantCulture));
        return Xml(new XDocument(new XElement(ns + "ListBucketResult",
            page.Select(entry => new XElement(ns + "Contents",
                new XElement(ns + "Key", entry.Key),
                new XElement(ns + "LastModified", entry.Value.Modified.ToString("O", CultureInfo.InvariantCulture)),
                new XElement(ns + "ETag", $"\"etag-{entry.Value.Generation}\""),
                new XElement(ns + "Size", Encoding.UTF8.GetByteCount(entry.Value.Content)))),
            new XElement(ns + "IsTruncated", next is null ? "false" : "true"),
            next is null ? null : new XElement(ns + "NextContinuationToken", next.Value.ToString(CultureInfo.InvariantCulture)))));
    }

    private HttpResponseMessage Azure(HttpRequestMessage request)
    {
        var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
        var path = Uri.UnescapeDataString(request.RequestUri.AbsolutePath);
        if (query["comp"] != "list")
        {
            return Get(path["/container/".Length..]);
        }

        var from = int.Parse(query["marker"] ?? "0", CultureInfo.InvariantCulture);
        var (page, next) = Page(query["prefix"] ?? string.Empty, null, from, int.Parse(query["maxresults"] ?? "5000", CultureInfo.InvariantCulture));
        return Xml(new XDocument(new XElement("EnumerationResults",
            new XElement("Blobs", page.Select(entry => new XElement("Blob",
                new XElement("Name", entry.Key),
                new XElement("Properties",
                    new XElement("Last-Modified", entry.Value.Modified.ToString("R", CultureInfo.InvariantCulture)),
                    new XElement("Etag", $"0x{entry.Value.Generation:X8}"),
                    new XElement("Content-Length", Encoding.UTF8.GetByteCount(entry.Value.Content)),
                    new XElement("Content-Type", "text/plain"))))),
            new XElement("NextMarker", next?.ToString(CultureInfo.InvariantCulture) ?? string.Empty))));
    }

    private HttpResponseMessage Gcs(HttpRequestMessage request, string? body)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post && path == "/token")
        {
            var form = HttpUtility.ParseQueryString(body ?? string.Empty);
            Assertions.Add(form["assertion"] ?? string.Empty);
            IssuedToken = $"gcs-token-{Assertions.Count}";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { access_token = IssuedToken, expires_in = 3600 }), Encoding.UTF8, "application/json") };
        }

        if (IssuedToken is not null && request.Headers.Authorization?.Parameter != IssuedToken)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
        const string objects = "/storage/v1/b/bucket/o";
        if (path.StartsWith(objects + "/", StringComparison.Ordinal) && query["alt"] == "media")
        {
            return Get(Uri.UnescapeDataString(path[(objects.Length + 1)..]));
        }

        var from = int.Parse(query["pageToken"] ?? "0", CultureInfo.InvariantCulture);
        var after = query["startOffset"];
        var (page, next) = Page(query["prefix"] ?? string.Empty, null, from, int.Parse(query["maxResults"] ?? "1000", CultureInfo.InvariantCulture));
        page = [.. page.Where(entry => after is null || string.CompareOrdinal(entry.Key, after) >= 0)];
        var answer = new Dictionary<string, object>
        {
            ["items"] = page.Select(entry => new Dictionary<string, object>
            {
                ["name"] = entry.Key,
                ["generation"] = entry.Value.Generation.ToString(CultureInfo.InvariantCulture),
                ["updated"] = entry.Value.Modified.ToString("O", CultureInfo.InvariantCulture),
                ["size"] = Encoding.UTF8.GetByteCount(entry.Value.Content).ToString(CultureInfo.InvariantCulture),
                ["contentType"] = "text/plain",
            }).ToList(),
        };
        if (next is not null)
        {
            answer["nextPageToken"] = next.Value.ToString(CultureInfo.InvariantCulture);
        }

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer), Encoding.UTF8, "application/json") };
    }

    private HttpResponseMessage WebDav(HttpRequestMessage request)
    {
        var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        const string root = "/dav/";
        var relative = path.StartsWith(root, StringComparison.Ordinal) ? path[root.Length..] : path.TrimStart('/');
        if (request.Method != new HttpMethod("PROPFIND"))
        {
            return Get(relative);
        }

        XNamespace d = "DAV:";
        var folder = relative.Length == 0 || relative.EndsWith('/', StringComparison.Ordinal) ? relative : relative + "/";
        var children = new SortedSet<string>(StringComparer.Ordinal);
        var files = new List<KeyValuePair<string, (string Content, int Generation, DateTimeOffset Modified)>>();
        foreach (var entry in _objects.Where(entry => entry.Key.StartsWith(folder, StringComparison.Ordinal)))
        {
            var rest = entry.Key[folder.Length..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                files.Add(entry);
            }
            else
            {
                children.Add(folder + rest[..(slash + 1)]);
            }
        }

        XElement Response(string href, XElement prop) => new(d + "response", new XElement(d + "href", href), new XElement(d + "propstat", prop, new XElement(d + "status", "HTTP/1.1 200 OK")));
        var multistatus = new XElement(d + "multistatus",
            Response(root + folder, new XElement(d + "prop", new XElement(d + "resourcetype", new XElement(d + "collection")))),
            children.Select(child => Response(root + Uri.EscapeDataString(child.TrimEnd('/')).Replace("%2F", "/", StringComparison.Ordinal) + "/", new XElement(d + "prop", new XElement(d + "resourcetype", new XElement(d + "collection"))))),
            files.Select(file => Response(root + string.Join('/', file.Key.Split('/').Select(Uri.EscapeDataString)), new XElement(d + "prop",
                new XElement(d + "resourcetype"),
                new XElement(d + "getetag", $"\"dav-{file.Value.Generation}\""),
                new XElement(d + "getlastmodified", file.Value.Modified.ToString("R", CultureInfo.InvariantCulture)),
                new XElement(d + "getcontentlength", Encoding.UTF8.GetByteCount(file.Value.Content)),
                new XElement(d + "getcontenttype", "text/plain; charset=utf-8")))));
        return new HttpResponseMessage((HttpStatusCode)207) { Content = new StringContent(new XDocument(multistatus).ToString(), Encoding.UTF8, "application/xml") };
    }

    private sealed class Factory(FakeStorage store) : IGuardedHttpClientFactory
    {
        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose) => new(store, disposeHandler: false);
    }
}

/// <summary>The fixture of a storage connector's kit: the connector over a fake store, and the credential it signs in with.</summary>
public abstract class StorageFixture : Conformance.ConnectorFixture
{
    protected StorageFixture(string kind, string settings, ConnectorAuthMethod? method = null, string? secret = null)
    {
        Store = new FakeStorage(kind);
        Secrets = new InMemorySecretStore();
        var credential = method is { } auth && secret is not null
            ? new ConnectorCredential(auth, Secrets.StoreAsync(SecretScope.Platform, "connector", secret, CancellationToken.None).GetAwaiter().GetResult())
            : null;
        Config = new ConnectorConfig(JsonElement.Parse(settings).Clone()) { Credential = credential };
    }

    public FakeStorage Store { get; }

    public InMemorySecretStore Secrets { get; }

    public override ConnectorConfig Config { get; }

    public override Task AddAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Store.Put(Key(externalId), content);
        return Task.CompletedTask;
    }

    public override Task ChangeAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Store.Put(Key(externalId), content);
        return Task.CompletedTask;
    }

    public override Task DeleteAsync(string externalId, CancellationToken cancellationToken)
    {
        Store.Delete(Key(externalId));
        return Task.CompletedTask;
    }

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        Store.ThrottleNext = TimeSpan.FromSeconds(5);
        return Task.FromResult(true);
    }

    /// <summary>The key the store holds an item under; the kit's ids are the keys.</summary>
    protected virtual string Key(string externalId) => externalId;
}

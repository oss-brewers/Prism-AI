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

namespace PrismRag.Plugins.Connectors.Web.Tests;

/// <summary>
/// A website, a feed and a JSON API in memory, for the web connectors' tests: pages with their content and time, a
/// robots file, a sitemap index over two sitemaps, an RSS feed of the pages, and an API that lists them a page at a time.
/// </summary>
public sealed class FakeWeb : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly SortedDictionary<string, (string Content, DateTimeOffset Modified)> _pages = new(StringComparer.Ordinal);

    /// <summary>The robots rules the site answers with; none when null (404).</summary>
    public string? Robots { get; set; } = "User-agent: *\nDisallow: /private/\nSitemap: https://site.example/sitemap-index.xml\n";

    /// <summary>Whether the sitemap gives each page's lastmod.</summary>
    public bool LastModified { get; set; } = true;

    /// <summary>Whether the feed is Atom rather than RSS 2.0.</summary>
    public bool Atom { get; set; }

    /// <summary>How the API pages its list: page, offset, cursor or link.</summary>
    public string Paging { get; set; } = "page";

    /// <summary>The most items one page of the API carries.</summary>
    public int PageSize { get; set; } = 2;

    /// <summary>When set, the next request is answered 429 with this wait.</summary>
    public TimeSpan? ThrottleNext { get; set; }

    /// <summary>The requests received, in order.</summary>
    public Collection<HttpRequestMessage> Requests { get; } = [];

    public DateTimeOffset Now { get; set; } = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public void Put(string id, string content)
    {
        lock (_gate)
        {
            Now = Now.AddMinutes(1);
            _pages[id] = (content, Now);
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            _pages.Remove(id);
        }
    }

    public IGuardedHttpClientFactory Clients() => new Factory(this);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (_gate)
        {
            Requests.Add(request);
            if (ThrottleNext is { } wait)
            {
                ThrottleNext = null;
                var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                throttled.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(wait);
                return Task.FromResult(throttled);
            }

            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            return Task.FromResult(path switch
            {
                "/robots.txt" => Robots is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Text(Robots, "text/plain"),
                "/sitemap-index.xml" => Xml(new XElement(Sm + "sitemapindex",
                    new XElement(Sm + "sitemap", new XElement(Sm + "loc", "https://site.example/sitemap-1.xml")),
                    new XElement(Sm + "sitemap", new XElement(Sm + "loc", "https://site.example/sitemap-2.xml")),
                    new XElement(Sm + "sitemap", new XElement(Sm + "loc", "https://elsewhere.example/sitemap.xml")))),
                "/sitemap-1.xml" => Sitemap(0),
                "/sitemap-2.xml" => Sitemap(1),
                "/feed.xml" => Feed(),
                "/api/items" => Api(request.RequestUri!),
                _ when path.StartsWith("/pages/", StringComparison.Ordinal) || path.StartsWith("/articles/", StringComparison.Ordinal) => Page(path[(path.IndexOf('/', 1, StringComparison.Ordinal) + 1)..]),
                _ when path.StartsWith("/api/items/", StringComparison.Ordinal) => Page(path["/api/items/".Length..]),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }
    }

    private static XNamespace Sm => "http://www.sitemaps.org/schemas/sitemap/0.9";

    private static HttpResponseMessage Text(string content, string type) => new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, type) };

    private static HttpResponseMessage Xml(XElement root) => Text(new XDocument(root).ToString(), "application/xml");

    private HttpResponseMessage Page(string id) => _pages.TryGetValue(id, out var page) ? Text(page.Content, "text/html") : new HttpResponseMessage(HttpStatusCode.NotFound);

    // Half of the pages in each of two sitemaps, and a private page that robots refuse.
    private HttpResponseMessage Sitemap(int half) =>
        Xml(new XElement(Sm + "urlset",
            _pages.Where((_, index) => index % 2 == half).Select(page => new XElement(Sm + "url",
                new XElement(Sm + "loc", $"https://site.example/pages/{Uri.EscapeDataString(page.Key)}"),
                LastModified ? new XElement(Sm + "lastmod", page.Value.Modified.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture)) : null)),
            half == 0 ? new XElement(Sm + "url", new XElement(Sm + "loc", "https://site.example/private/secret")) : null));

    private HttpResponseMessage Feed()
    {
        if (Atom)
        {
            XNamespace a = "http://www.w3.org/2005/Atom";
            return Xml(new XElement(a + "feed", _pages.Select(page => new XElement(a + "entry",
                new XElement(a + "id", page.Key),
                new XElement(a + "title", $"Title of {page.Key}"),
                new XElement(a + "link", new XAttribute("href", $"https://site.example/articles/{page.Key}")),
                new XElement(a + "updated", page.Value.Modified.ToString("O", CultureInfo.InvariantCulture)),
                new XElement(a + "summary", $"<p>{page.Value.Content}</p>")))));
        }

        return Xml(new XElement("rss", new XAttribute("version", "2.0"), new XElement("channel", _pages.Select(page => new XElement("item",
            new XElement("guid", page.Key),
            new XElement("title", $"Title of {page.Key}"),
            new XElement("link", $"https://site.example/articles/{page.Key}"),
            new XElement("pubDate", page.Value.Modified.ToString("R", CultureInfo.InvariantCulture)),
            new XElement("description", $"<p>{page.Value.Content}</p>"))))));
    }

    private HttpResponseMessage Api(Uri address)
    {
        var query = HttpUtility.ParseQueryString(address.Query);
        var all = _pages.ToList();
        var from = Paging switch
        {
            "page" => (int.Parse(query["page"] ?? "1", CultureInfo.InvariantCulture) - 1) * PageSize,
            "offset" => int.Parse(query["offset"] ?? "0", CultureInfo.InvariantCulture),
            _ => int.Parse(query["cursor"] ?? query["from"] ?? "0", CultureInfo.InvariantCulture),
        };
        var slice = all.Skip(from).Take(PageSize).ToList();
        var more = from + slice.Count < all.Count;
        var answer = new Dictionary<string, object?>
        {
            ["data"] = new Dictionary<string, object>
            {
                ["items"] = slice.Select(page => new { attributes = new { id = page.Key, title = $"Title of {page.Key}", body = page.Value.Content, updated_at = page.Value.Modified.ToString("O", CultureInfo.InvariantCulture) } }).ToList(),
            },
            ["next_cursor"] = Paging == "cursor" && more ? (from + slice.Count).ToString(CultureInfo.InvariantCulture) : null,
            ["links"] = new { next = Paging == "link" && more ? $"/api/items?from={from + slice.Count}" : null },
        };
        return Text(JsonSerializer.Serialize(answer), "application/json");
    }

    private sealed class Factory(FakeWeb web) : IGuardedHttpClientFactory
    {
        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose) => new(web, disposeHandler: false);
    }
}

/// <summary>The fixture of a web connector's kit over the fake site.</summary>
public abstract class WebFixture : Conformance.ConnectorFixture
{
    protected WebFixture(string settings, ConnectorAuthMethod? method = null, string? secret = null)
    {
        Secrets = new InMemorySecretStore();
        var credential = method is { } auth && secret is not null
            ? new ConnectorCredential(auth, Secrets.StoreAsync(SecretScope.Platform, "connector", secret, CancellationToken.None).GetAwaiter().GetResult())
            : null;
        Config = new ConnectorConfig(JsonElement.Parse(settings).Clone()) { Credential = credential };
    }

    public FakeWeb Web { get; } = new();

    public InMemorySecretStore Secrets { get; }

    public override ConnectorConfig Config { get; }

    public override Task AddAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Web.Put(externalId, content);
        return Task.CompletedTask;
    }

    public override Task ChangeAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Web.Put(externalId, content);
        return Task.CompletedTask;
    }

    public override Task DeleteAsync(string externalId, CancellationToken cancellationToken)
    {
        Web.Delete(externalId);
        return Task.CompletedTask;
    }

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        Web.ThrottleNext = TimeSpan.FromSeconds(5);
        return Task.FromResult(true);
    }
}

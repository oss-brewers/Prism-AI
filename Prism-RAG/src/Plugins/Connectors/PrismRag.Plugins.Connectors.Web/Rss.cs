using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Web;

/// <summary>
/// A news feed (FR-CON-010; plugin <c>connector.rss</c>), RSS 2.0 or Atom: each item becomes an HTML document of its
/// title and content, or, when the source says so, of the article its link leads to. An item's GUID or id is its
/// identity, and its date its version. A feed shows its latest items only: an item that leaves the feed is gone at the
/// next prune of the link.
/// </summary>
public sealed class RssConnector(IGuardedHttpClientFactory clients, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "rss";

    private static readonly XNamespace _atom = "http://www.w3.org/2005/Atom";

    private static readonly XNamespace _content = "http://purl.org/rss/1.0/modules/content/";

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "RSS or Atom feed",
        AuthMethods = [ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["url"],"properties":{
              "url":{"type":"string","maxLength":2000,"description":"The feed's address."},
              "fetchArticles":{"type":"boolean","description":"Read the article each item links to, rather than the item's own content."}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
            await ItemsAsync(config, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = await ItemsAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(items.Select(item => item.Item).ToAsyncEnumerable(), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var item in await ItemsAsync(request.Config, cancellationToken).ConfigureAwait(false))
        {
            yield return item.Item.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        var found = (await ItemsAsync(config, cancellationToken).ConfigureAwait(false)).Where(candidate => candidate.Item.Reference.ExternalId == item.ExternalId).ToList();
        if (found.Count == 0)
        {
            throw new PermanentPortException($"The item {item.ExternalId} is no longer in the feed.");
        }

        var entry = found[0];
        if (new ConnectorSettings(config.Settings).Flag("fetchArticles", false) && entry.Item.Url is { } link)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, link);
            return await ConnectorSupport.StreamAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
        }

        var title = WebUtility.HtmlEncode(entry.Title);
        return new MemoryStream(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>{title}</title></head><body><h1>{title}</h1>{entry.Html}</body></html>"));
    }

    /// <summary>The items of a feed, RSS 2.0 or Atom: each one's identity, title, content, link and date.</summary>
    public static IReadOnlyList<(string Id, string Title, string Html, Uri? Link, string? Date)> Parse(string feed)
    {
        var root = XDocument.Parse(feed).Root ?? throw new PermanentPortException("The feed is empty.");
        var items = new List<(string, string, string, Uri?, string?)>();
        if (root.Name == _atom + "feed")
        {
            foreach (var entry in root.Elements(_atom + "entry"))
            {
                var link = entry.Elements(_atom + "link").FirstOrDefault(element => (string?)element.Attribute("rel") is null or "alternate")?.Attribute("href")?.Value;
                var id = entry.Element(_atom + "id")?.Value.Trim() ?? link;
                if (id is null)
                {
                    continue;
                }

                items.Add((id, entry.Element(_atom + "title")?.Value.Trim() ?? id, (entry.Element(_atom + "content") ?? entry.Element(_atom + "summary"))?.Value ?? string.Empty,
                    WebAddress(link), (entry.Element(_atom + "updated") ?? entry.Element(_atom + "published"))?.Value.Trim()));
            }

            return items;
        }

        foreach (var item in root.Element("channel")?.Elements("item") ?? root.Elements("item"))
        {
            var link = item.Element("link")?.Value.Trim();
            var id = item.Element("guid")?.Value.Trim() is { Length: > 0 } guid ? guid : link;
            if (id is null)
            {
                continue;
            }

            items.Add((id, item.Element("title")?.Value.Trim() ?? id, (item.Element(_content + "encoded") ?? item.Element("description"))?.Value ?? string.Empty,
                WebAddress(link), item.Element("pubDate")?.Value.Trim()));
        }

        return items;
    }

    // An item's link when it is an absolute http or https address; on Unix a relative link ("/posts/1") would otherwise parse
    // as a file URI.
    private static Uri? WebAddress(string? link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" ? address : null;

    private static List<ValidationIssue> Check(ConnectorSettings settings) =>
        settings.Address("url") is null ? [new("url", "Give the feed's http or https address.")] : [];

    private async Task<List<(SourceItem Item, string Title, string Html)>> ItemsAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, settings.Address("url")!);
        var parsed = Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
        return [.. parsed
            .GroupBy(entry => entry.Id, StringComparer.Ordinal).Select(group => group.First())
            .Select(entry =>
            {
                // An item without a date is known by its content.
                var version = entry.Date ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Title + "\n" + entry.Html)));
                return (new SourceItem(new SourceItemRef(entry.Id, version, ConnectorSupport.Date(entry.Date)), Name(entry.Title))
                {
                    MediaType = "text/html",
                    Url = entry.Link,
                }, entry.Title, entry.Html);
            })
            .OrderBy(entry => entry.Item1.Reference.ExternalId, StringComparer.Ordinal)];
    }

    // A title as a document's name, without the characters a file name cannot hold.
    private static string Name(string title)
    {
        var clean = new string([.. title.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : ' ')]).Trim();
        clean = clean.Length > 120 ? clean[..120].Trim() : clean;
        return (clean.Length == 0 ? "item" : clean) + ".html";
    }
}

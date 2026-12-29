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
/// A website by its sitemap (FR-CON-010; plugin <c>connector.sitemap</c>): the pages a sitemap lists, through nested
/// sitemap indexes, on the site's own host, that the site's robots rules allow, read as HTML; the platform's HTML parser
/// extracts each page's main content when it is ingested. A page's <c>lastmod</c> is its version; a page without one is
/// fetched to hash its content, so that only a changed page is ingested again.
/// </summary>
public sealed class SitemapConnector(IGuardedHttpClientFactory clients, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "sitemap";

    /// <summary>The user agent the robots rules are read for, besides <c>*</c>.</summary>
    public const string Agent = "PrismRag";

    private const int MaximumDepth = 5;

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Website (sitemap)",
        AuthMethods = [ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["url"],"properties":{
              "url":{"type":"string","maxLength":2000,"description":"The sitemap's address, or the site's, whose robots.txt names its sitemaps (/sitemap.xml when it names none)."},
              "maxPages":{"type":"integer","minimum":1,"maximum":100000,"description":"The most pages read; 10000 when not given."},
              "scope":{"type":"object","properties":{"prefix":{"type":"string","description":"Only the pages whose path starts with it."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
            await PagesAsync(config, hashUndated: false, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var pages = await PagesAsync(request.Config, hashUndated: true, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(pages.ToAsyncEnumerable(), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var page in await PagesAsync(request.Config, hashUndated: false, cancellationToken).ConfigureAwait(false))
        {
            yield return page.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(item.ExternalId));
        return await ConnectorSupport.StreamAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The robots rules of a site for this agent: whether a path may be read (the longest matching rule decides, an allow winning a tie).</summary>
    public static Func<string, bool> Robots(string robots)
    {
        ArgumentNullException.ThrowIfNull(robots);
        var groups = new List<(List<string> Agents, List<(bool Allow, string Path)> Rules)>();
        (List<string> Agents, List<(bool, string)> Rules)? current = null;
        var lastWasAgent = false;
        foreach (var raw in robots.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }

            var field = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (field.Equals("user-agent", StringComparison.OrdinalIgnoreCase))
            {
                if (current is null || !lastWasAgent)
                {
                    current = ([], []);
                    groups.Add(current.Value);
                }

                current.Value.Agents.Add(value);
                lastWasAgent = true;
            }
            else if (current is { } group && (field.Equals("allow", StringComparison.OrdinalIgnoreCase) || field.Equals("disallow", StringComparison.OrdinalIgnoreCase)))
            {
                lastWasAgent = false;
                if (value.Length > 0)
                {
                    group.Rules.Add((field.Equals("allow", StringComparison.OrdinalIgnoreCase), value));
                }
            }
            else
            {
                lastWasAgent = false;
            }
        }

        var mine = groups.Where(group => group.Agents.Any(agent => agent.Equals(Agent, StringComparison.OrdinalIgnoreCase))).ToList();
        var rules = (mine.Count > 0 ? mine : groups.Where(group => group.Agents.Contains("*"))).SelectMany(group => group.Rules).ToList();
        return path =>
        {
            var best = rules.Where(rule => Matches(path, rule.Path)).OrderByDescending(rule => rule.Path.Length).ThenByDescending(rule => rule.Allow).FirstOrDefault();
            return best.Path is null || best.Allow;
        };
    }

    /// <summary>The sitemaps that robots rules name.</summary>
    public static IReadOnlyList<Uri> SitemapsOf(string robots, Uri site)
    {
        ArgumentNullException.ThrowIfNull(robots);
        return [.. robots.Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith("sitemap:", StringComparison.OrdinalIgnoreCase))
            .Select(line => Uri.TryCreate(site, line[8..].Trim(), out var address) ? address : null)
            .OfType<Uri>()];
    }

    private static bool Matches(string path, string pattern)
    {
        var anchored = pattern.EndsWith('$', StringComparison.Ordinal);
        var parts = (anchored ? pattern[..^1] : pattern).Split('*');
        var position = 0;
        for (var index = 0; index < parts.Length; index++)
        {
            var found = index == 0 ? (path.StartsWith(parts[0], StringComparison.Ordinal) ? 0 : -1) : path.IndexOf(parts[index], position, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            position = found + parts[index].Length;
        }

        return !anchored || position == path.Length || (parts[^1].Length == 0);
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings) =>
        settings.Address("url") is null ? [new("url", "Give the http or https address of the sitemap or the site.")] : [];

    // The pages of the site, in address order: the sitemaps followed, the robots rules and the scope applied.
    private async Task<List<SourceItem>> PagesAsync(ConnectorConfig config, bool hashUndated, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var url = settings.Address("url")!;
        var site = new Uri(url.GetLeftPart(UriPartial.Authority) + "/");
        var robots = await RobotsAsync(site, cancellationToken).ConfigureAwait(false);
        var allowed = Robots(robots);
        var maximum = Math.Clamp(settings.Number("maxPages", 10_000), 1, 100_000);
        var prefix = settings.Scoped("prefix");
        var sitemaps = url.AbsolutePath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || url.AbsolutePath.EndsWith(".xml.gz", StringComparison.OrdinalIgnoreCase)
            ? [url]
            : SitemapsOf(robots, site) is { Count: > 0 } named ? named : [new Uri(site, "sitemap.xml")];

        var pages = new Dictionary<string, SourceItem>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<(Uri Sitemap, int Depth)>(sitemaps.Select(sitemap => (sitemap, 0)));
        while (pending.TryDequeue(out var next) && pages.Count < maximum)
        {
            if (!seen.Add(next.Sitemap.AbsoluteUri) || !SameHost(next.Sitemap, site))
            {
                continue;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, next.Sitemap);
            string text;
            try
            {
                text = await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
            }
            catch (PermanentPortException failure)
            {
                throw new PermanentPortException($"The sitemap {next.Sitemap} could not be read; name the sitemap's address: {failure.Message}");
            }

            var root = XDocument.Parse(text).Root ?? throw new PermanentPortException($"The sitemap {next.Sitemap} is empty.");
            var ns = root.Name.Namespace;
            if (root.Name.LocalName == "sitemapindex")
            {
                foreach (var child in root.Elements(ns + "sitemap"))
                {
                    if (next.Depth < MaximumDepth && Uri.TryCreate(child.Element(ns + "loc")?.Value.Trim(), UriKind.Absolute, out var location))
                    {
                        pending.Enqueue((location, next.Depth + 1));
                    }
                }

                continue;
            }

            foreach (var entry in root.Elements(ns + "url"))
            {
                if (!Uri.TryCreate(entry.Element(ns + "loc")?.Value.Trim(), UriKind.Absolute, out var page) || !SameHost(page, site)
                    || !allowed(page.PathAndQuery) || (prefix is not null && !page.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                    || pages.ContainsKey(page.AbsoluteUri) || pages.Count >= maximum)
                {
                    continue;
                }

                var modified = ConnectorSupport.Date(entry.Element(ns + "lastmod")?.Value.Trim());
                var version = entry.Element(ns + "lastmod")?.Value.Trim() is { Length: > 0 } lastmod ? lastmod : null;
                if (version is null && hashUndated)
                {
                    version = await HashAsync(page, cancellationToken).ConfigureAwait(false);
                }

                pages[page.AbsoluteUri] = new SourceItem(new SourceItemRef(page.AbsoluteUri, version, modified), NameOf(page))
                {
                    MediaType = "text/html",
                    Url = page,
                    Path = ConnectorSupport.FolderOf(page.AbsolutePath),
                };
            }
        }

        return [.. pages.Values.OrderBy(page => page.Reference.ExternalId, StringComparer.Ordinal)];
    }

    private static bool SameHost(Uri address, Uri site) => string.Equals(address.Host, site.Host, StringComparison.OrdinalIgnoreCase);

    private static string NameOf(Uri page) =>
        ConnectorSupport.NameOf(page.AbsolutePath) is { Length: > 0 } name ? Uri.UnescapeDataString(name) : page.Host;

    // The site's robots rules; a site without them allows every page.
    private async Task<string> RobotsAsync(Uri site, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(site, "robots.txt"));
        try
        {
            return await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentPortException)
        {
            return string.Empty;
        }
    }

    // The hash of a page that gives no time it changed, as its version.
    private async Task<string> HashAsync(Uri page, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, page);
        var content = await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }
}

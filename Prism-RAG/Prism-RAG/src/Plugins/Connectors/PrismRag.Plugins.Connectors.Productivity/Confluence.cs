using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Productivity;

/// <summary>
/// The pages and blog posts of Confluence (FR-CON-010; plugin <c>connector.confluence</c>), of a space or of every space
/// the account reads, found by a CQL search ordered by their time of change: a later sync asks only for what changed
/// since the last one's latest change. A page is an HTML document of its title and body in the storage format, which
/// the HTML parser reads; its version number is its version. It signs in with an account's e-mail and API token
/// (Confluence Cloud) or a personal access token (Data Center).
/// </summary>
public sealed class ConfluenceConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "confluence";

    private const int PageSize = 50;

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Confluence",
        AuthMethods = [ConnectorAuthMethod.Basic, ConnectorAuthMethod.ApiKey],
        Capabilities = ConnectorCapabilities.IncrementalCursor,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["baseUrl"],"properties":{
              "baseUrl":{"type":"string","maxLength":500,"description":"The address of Confluence, as https://example.atlassian.net/wiki."},
              "space":{"type":"string","maxLength":100,"description":"Only this space's key."},
              "scope":{"type":"object","properties":{"space":{"type":"string","description":"A link's own space."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            using var _ = await SearchAsync(config, null, 0, 1, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The checkpoint is the latest change seen; the search's minutes overlap, and the fingerprints skip what it gives again.
        var since = request.Checkpoint;
        var latest = since;
        for (var start = 0; ;)
        {
            using var page = await SearchAsync(request.Config, since, start, PageSize, cancellationToken).ConfigureAwait(false);
            var results = page.RootElement.GetProperty("results");
            var items = results.EnumerateArray().Select(result => Map(result, BaseUrl(request.Config))).ToList();
            foreach (var item in items)
            {
                if (item.Reference.ModifiedAt is { } modified && (latest is null || modified > DateTimeOffset.Parse(latest, CultureInfo.InvariantCulture)))
                {
                    latest = modified.ToString("O", CultureInfo.InvariantCulture);
                }
            }

            // The server may give fewer results than asked for: the next page starts after those given.
            start += results.GetArrayLength();
            var more = page.RootElement.TryGetProperty("_links", out var links) && links.TryGetProperty("next", out _) && results.GetArrayLength() > 0;
            yield return new SourceBatch(items, more ? since : latest);
            if (!more)
            {
                yield break;
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await foreach (var batch in SyncAsync(new SyncRequest(request.Config), cancellationToken).ConfigureAwait(false))
        {
            foreach (var item in batch.Items)
            {
                yield return item.Reference;
            }
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        using var request = await RequestAsync(config, new Uri(BaseUrl(config), $"rest/api/content/{Uri.EscapeDataString(item.ExternalId)}?expand=body.storage"), cancellationToken).ConfigureAwait(false);
        using var page = JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
        var title = WebUtility.HtmlEncode(page.RootElement.GetProperty("title").GetString());
        var body = page.RootElement.GetProperty("body").GetProperty("storage").GetProperty("value").GetString();
        return new MemoryStream(Encoding.UTF8.GetBytes($"<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>{title}</title></head><body><h1>{title}</h1>{body}</body></html>"));
    }

    /// <summary>A search result as a source item: its id, version number, title, space, author and address.</summary>
    public static SourceItem Map(JsonElement content, Uri baseUrl)
    {
        ArgumentNullException.ThrowIfNull(baseUrl);
        var id = content.GetProperty("id").GetString()!;
        var title = content.TryGetProperty("title", out var given) ? given.GetString() ?? id : id;
        var version = content.TryGetProperty("version", out var history) ? history : default;
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["content_type"] = content.TryGetProperty("type", out var type) ? type.GetString() ?? "page" : "page" };
        if (version.ValueKind == JsonValueKind.Object && version.TryGetProperty("by", out var by) && by.TryGetProperty("displayName", out var author) && author.GetString() is { } who)
        {
            metadata["author"] = who;
        }

        string? space = null;
        if (content.TryGetProperty("space", out var spaceElement) && spaceElement.TryGetProperty("key", out var key))
        {
            space = key.GetString();
            metadata["space"] = space ?? string.Empty;
        }

        var webui = content.TryGetProperty("_links", out var links) && links.TryGetProperty("webui", out var web) ? web.GetString() : null;
        return new SourceItem(
            new SourceItemRef(
                id,
                version.ValueKind == JsonValueKind.Object && version.TryGetProperty("number", out var number) ? number.GetRawText() : null,
                ConnectorSupport.Date(version.ValueKind == JsonValueKind.Object && version.TryGetProperty("when", out var when) ? when.GetString() : null)),
            title + ".html")
        {
            MediaType = "text/html",
            Path = space is null ? null : "/" + space,
            Url = webui is null ? null : new Uri(baseUrl, webui.TrimStart('/')),
            Metadata = metadata,
        };
    }

    /// <summary>The CQL of a search: pages and blog posts, of a space, changed since a time, oldest change first.</summary>
    public static string Cql(string? space, DateTimeOffset? since)
    {
        var clauses = new List<string> { "type in (page, blogpost)" };
        if (space is not null)
        {
            clauses.Add($"space = \"{space.Replace("\"", string.Empty, StringComparison.Ordinal)}\"");
        }

        if (since is { } time)
        {
            clauses.Add($"lastmodified >= \"{time.UtcDateTime:yyyy-MM-dd HH:mm}\"");
        }

        return string.Join(" and ", clauses) + " order by lastmodified asc";
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings) =>
        settings.Address("baseUrl") is null ? [new("baseUrl", "Give the http or https address of Confluence, as https://example.atlassian.net/wiki.")] : [];

    private static Uri BaseUrl(ConnectorConfig config) => new(new ConnectorSettings(config.Settings).Address("baseUrl")!.AbsoluteUri.TrimEnd('/') + "/");

    private async Task<JsonDocument> SearchAsync(ConnectorConfig config, string? since, int start, int limit, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var cql = Cql(settings.Scoped("space") ?? settings.Text("space"), since is null ? null : DateTimeOffset.Parse(since, CultureInfo.InvariantCulture));
        using var request = await RequestAsync(config, new Uri(BaseUrl(config),
            $"rest/api/content/search?cql={Uri.EscapeDataString(cql)}&start={start.ToString(CultureInfo.InvariantCulture)}&limit={limit.ToString(CultureInfo.InvariantCulture)}&expand=version,space"), cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, Uri address, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);
        if (config.Credential?.Method == ConnectorAuthMethod.Basic && ConnectorSupport.Basic(secret) is { } basic)
        {
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(ConnectorSupport.BasicHeader(basic.User, basic.Password));
        }
        else if (secret is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        }

        return request;
    }
}

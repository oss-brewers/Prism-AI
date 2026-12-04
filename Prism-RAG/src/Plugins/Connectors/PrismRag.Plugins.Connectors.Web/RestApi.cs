using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Web;

/// <summary>
/// A JSON API by a declarative mapping (FR-CON-010; plugin <c>connector.rest</c>): a list endpoint, read page by page
/// (by page number, offset, a cursor in the answer, or a link to the next page), the array of items at a path in each
/// answer, and the fields of an item that hold its id, its time of change, its title and its content, or a detail
/// endpoint that gives its content. An item's time of change is its version, or the hash of the item when it has none.
/// </summary>
public sealed class RestApiConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "rest";

    /// <summary>The most pages a listing reads.</summary>
    public const int MaximumPages = 1000;

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    // The content of the items of the latest listing of each list endpoint, which a fetch reads without listing again.
    private readonly ConcurrentDictionary<string, string> _contents = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "REST API",
        AuthMethods = [ConnectorAuthMethod.ApiKey, ConnectorAuthMethod.Basic, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["listUrl","idField"],"properties":{
              "listUrl":{"type":"string","maxLength":2000,"description":"The address of the list endpoint."},
              "itemsPath":{"type":"string","maxLength":200,"description":"The dotted path of the array of items in an answer; the answer itself when not given."},
              "idField":{"type":"string","maxLength":200,"description":"The dotted path of an item's id."},
              "updatedField":{"type":"string","maxLength":200,"description":"The dotted path of the time an item last changed."},
              "titleField":{"type":"string","maxLength":200,"description":"The dotted path of an item's title, its document's name."},
              "contentField":{"type":"string","maxLength":200,"description":"The dotted path of an item's content."},
              "detailUrl":{"type":"string","maxLength":2000,"description":"The address of an item's content, with {id} in it; used when there is no content field."},
              "contentType":{"type":"string","maxLength":100,"description":"The media type of the content; text/plain when not given."},
              "itemUrl":{"type":"string","maxLength":2000,"description":"The address of an item at the source, with {id} in it, which citations link back to."},
              "apiKeyHeader":{"type":"string","maxLength":100,"description":"The header a key is sent in; Authorization with Bearer when not given."},
              "pagination":{"type":"object","properties":{
                "style":{"enum":["none","page","offset","cursor","link"]},
                "pageParam":{"type":"string"},"sizeParam":{"type":"string"},"pageSize":{"type":"integer","minimum":1,"maximum":1000},
                "startPage":{"type":"integer","minimum":0},
                "cursorField":{"type":"string"},"cursorParam":{"type":"string"},"nextLinkField":{"type":"string"}}},
              "scope":{"type":"object"}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
            await ListAsync(config, maximumPages: 1, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = await ListAsync(request.Config, MaximumPages, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(items.ToAsyncEnumerable(), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var item in await ListAsync(request.Config, MaximumPages, cancellationToken).ConfigureAwait(false))
        {
            yield return item.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        var settings = new ConnectorSettings(config.Settings);
        if (settings.Text("detailUrl") is { } detail)
        {
            using var request = await RequestAsync(config, new Uri(detail.Replace("{id}", Uri.EscapeDataString(item.ExternalId), StringComparison.Ordinal)), cancellationToken).ConfigureAwait(false);
            return await ConnectorSupport.StreamAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
        }

        var key = $"{settings.Address("listUrl")?.AbsoluteUri}|{item.ExternalId}";
        if (!_contents.TryGetValue(key, out var content))
        {
            await ListAsync(config, MaximumPages, cancellationToken).ConfigureAwait(false);
            if (!_contents.TryGetValue(key, out content))
            {
                throw new PermanentPortException($"The item {item.ExternalId} is no longer listed.");
            }
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(content));
    }

    /// <summary>The value at a dotted path of a JSON value (<c>data.items</c>, <c>attributes.title</c>), or null.</summary>
    public static JsonElement? At(JsonElement value, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return value;
        }

        var current = value;
        foreach (var part in path.Split('.'))
        {
            if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty(part, out var next))
            {
                current = next;
            }
            else if (current.ValueKind == JsonValueKind.Array && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < current.GetArrayLength())
            {
                current = current[index];
            }
            else
            {
                return null;
            }
        }

        return current.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : current;
    }

    private static string? TextOf(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } other => other.GetRawText(),
        { ValueKind: JsonValueKind.Object or JsonValueKind.Array } structured => structured.GetRawText(),
        _ => null,
    };

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        if (settings.Address("listUrl") is null)
        {
            issues.Add(new("listUrl", "Give the list endpoint's http or https address."));
        }

        if (settings.Text("idField") is null)
        {
            issues.Add(new("idField", "Name the field that holds an item's id."));
        }

        if (settings.Text("contentField") is null && settings.Text("detailUrl") is null)
        {
            issues.Add(new("contentField", "Name the field that holds an item's content, or give a detail address with {id}."));
        }
        else if (settings.Text("detailUrl") is { } given && (!given.Contains("{id}", StringComparison.Ordinal) || !Uri.TryCreate(given.Replace("{id}", "id", StringComparison.Ordinal), UriKind.Absolute, out _)))
        {
            issues.Add(new("detailUrl", "The detail address is an http or https address with {id} in it."));
        }

        return issues;
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, Uri address, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);
        switch (config.Credential?.Method)
        {
            case ConnectorAuthMethod.Basic when ConnectorSupport.Basic(secret) is { } basic:
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(ConnectorSupport.BasicHeader(basic.User, basic.Password));
                break;
            case ConnectorAuthMethod.ApiKey when secret is not null:
                if (new ConnectorSettings(config.Settings).Text("apiKeyHeader") is { } header)
                {
                    request.Headers.TryAddWithoutValidation(header, secret);
                }
                else
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                }

                break;
        }

        return request;
    }

    // Every item of the list endpoint, page by page, in id order; the content of each kept for its fetch.
    private async Task<List<SourceItem>> ListAsync(ConnectorConfig config, int maximumPages, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var listUrl = settings.Address("listUrl")!;
        var paging = settings.Element("pagination") is { ValueKind: JsonValueKind.Object } given ? given : default;
        string? Paging(string name) => paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        int PagingNumber(string name, int fallback) => paging.ValueKind == JsonValueKind.Object && paging.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : fallback;
        var style = Paging("style") ?? "none";
        var pageSize = Math.Clamp(PagingNumber("pageSize", 100), 1, 1000);
        var page = PagingNumber("startPage", 1);
        var offset = 0;
        string? cursor = null;
        Uri? next = listUrl;
        var items = new Dictionary<string, SourceItem>(StringComparer.Ordinal);
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var read = 0; next is not null && read < maximumPages; read++)
        {
            var address = style switch
            {
                "page" => With(listUrl, (Paging("pageParam") ?? "page", page.ToString(CultureInfo.InvariantCulture)), (Paging("sizeParam") ?? "per_page", pageSize.ToString(CultureInfo.InvariantCulture))),
                "offset" => With(listUrl, (Paging("pageParam") ?? "offset", offset.ToString(CultureInfo.InvariantCulture)), (Paging("sizeParam") ?? "limit", pageSize.ToString(CultureInfo.InvariantCulture))),
                "cursor" when cursor is not null => With(listUrl, (Paging("cursorParam") ?? "cursor", cursor)),
                _ => next,
            };
            using var request = await RequestAsync(config, address, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
            var array = At(document.RootElement, settings.Text("itemsPath"));
            if (array is not { ValueKind: JsonValueKind.Array } list)
            {
                throw new PermanentPortException($"The answer of {address.Host} has no array of items at '{settings.Text("itemsPath") ?? "(the answer)"}'.");
            }

            // A field of an item, when the mapping names one.
            string? Field(JsonElement entry, string name) => settings.Text(name) is { } path ? TextOf(At(entry, path)) : null;
            var count = 0;
            foreach (var entry in list.EnumerateArray())
            {
                count++;
                if (Field(entry, "idField") is not { Length: > 0 } id || items.ContainsKey(id))
                {
                    continue;
                }

                var updated = Field(entry, "updatedField");
                var content = settings.Text("contentField") is not null ? Field(entry, "contentField") ?? string.Empty : null;
                var version = updated ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(entry.GetRawText())));
                var title = Field(entry, "titleField") ?? id;
                items[id] = new SourceItem(new SourceItemRef(id, version, ConnectorSupport.Date(updated)), title)
                {
                    MediaType = settings.Text("contentType") ?? "text/plain",
                    Url = settings.Text("itemUrl") is { } template && Uri.TryCreate(template.Replace("{id}", Uri.EscapeDataString(id), StringComparison.Ordinal), UriKind.Absolute, out var itemUrl) ? itemUrl : null,
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["source_id"] = id },
                };
                if (content is not null)
                {
                    contents[$"{listUrl.AbsoluteUri}|{id}"] = content;
                }
            }

            (page, offset) = (page + 1, offset + count);
            switch (style)
            {
                case "page" or "offset":
                    next = count < pageSize ? null : listUrl;
                    break;
                case "cursor":
                    cursor = TextOf(At(document.RootElement, Paging("cursorField") ?? "next_cursor"));
                    next = string.IsNullOrEmpty(cursor) || count == 0 ? null : listUrl;
                    break;
                case "link":
                    next = TextOf(At(document.RootElement, Paging("nextLinkField") ?? "next")) is { Length: > 0 } link && Uri.TryCreate(address, link, out var following) ? following : null;
                    break;
                default:
                    next = null;
                    break;
            }
        }

        foreach (var (key, content) in contents)
        {
            _contents[key] = content;
        }

        return [.. items.Values.OrderBy(item => item.Reference.ExternalId, StringComparer.Ordinal)];
    }

    // An address with query parameters set.
    private static Uri With(Uri address, params (string Name, string Value)[] parameters)
    {
        var query = System.Web.HttpUtility.ParseQueryString(address.Query);
        foreach (var (name, value) in parameters)
        {
            query[name] = value;
        }

        return new UriBuilder(address) { Query = query.ToString() }.Uri;
    }
}

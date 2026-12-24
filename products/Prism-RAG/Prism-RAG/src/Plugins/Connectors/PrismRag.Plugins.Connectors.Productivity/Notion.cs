using System.Globalization;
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
/// The pages of Notion (FR-CON-010; plugin <c>connector.notion</c>), database rows among them, that the integration was
/// shared with, or those under a page: found by the search ordered by their last edit, a later sync stopping at the last
/// one's latest edit. A page becomes Markdown: its title, its properties, and its blocks with those nested in them. It
/// signs in with an internal integration's token.
/// </summary>
public sealed class NotionConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "notion";

    /// <summary>The version of the Notion API the requests ask for.</summary>
    public const string ApiVersion = "2022-06-28";

    private const int MaximumDepth = 3;

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Notion",
        AuthMethods = [ConnectorAuthMethod.ApiKey],
        Capabilities = ConnectorCapabilities.IncrementalCursor,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "rootPageId":{"type":"string","maxLength":100,"description":"Only this page and the pages directly under it."},
              "apiEndpoint":{"type":"string","maxLength":500,"description":"The API's address; https://api.notion.com/v1/ when not given."},
              "scope":{"type":"object","properties":{"rootPageId":{"type":"string","description":"A link's own page."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            using var _ = await SearchAsync(config, null, 1, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var since = request.Checkpoint is { } checkpoint ? DateTimeOffset.Parse(checkpoint, CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        var root = Root(new ConnectorSettings(request.Config.Settings));
        DateTimeOffset? latest = since;
        string? cursor = null;
        while (true)
        {
            using var page = await SearchAsync(request.Config, cursor, 100, cancellationToken).ConfigureAwait(false);
            var items = new List<SourceItem>();
            var older = false;
            foreach (var result in page.RootElement.GetProperty("results").EnumerateArray())
            {
                var item = Map(result);
                var edited = item.Reference.ModifiedAt;
                if (since is { } from && edited is { } at && at < from)
                {
                    // The search gives the latest edits first: the rest are older than the last sync.
                    older = true;
                    break;
                }

                if (edited is { } time && (latest is null || time > latest))
                {
                    latest = time;
                }

                if (root is null || result.GetProperty("id").GetString() == root || ParentOf(result) == root)
                {
                    items.Add(item);
                }
            }

            cursor = page.RootElement.TryGetProperty("has_more", out var more) && more.GetBoolean() && !older && page.RootElement.TryGetProperty("next_cursor", out var next) ? next.GetString() : null;
            if (cursor is null)
            {
                yield return new SourceBatch(items, latest?.ToString("O", CultureInfo.InvariantCulture));
                yield break;
            }

            // Until the search has gone back to the last sync, a resumed run starts again from it.
            yield return new SourceBatch(items, request.Checkpoint);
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
        var id = Uri.EscapeDataString(item.ExternalId);
        using var page = await GetAsync(config, $"pages/{id}", cancellationToken).ConfigureAwait(false);
        var markdown = new StringBuilder();
        markdown.Append("# ").Append(TitleOf(page.RootElement)).Append("\n\n");
        foreach (var property in page.RootElement.GetProperty("properties").EnumerateObject())
        {
            if (PropertyText(property.Value) is { Length: > 0 } value && property.Value.GetProperty("type").GetString() != "title")
            {
                markdown.Append("- **").Append(property.Name).Append("**: ").Append(value).Append('\n');
            }
        }

        markdown.Append('\n');
        await BlocksAsync(config, item.ExternalId, markdown, 0, cancellationToken).ConfigureAwait(false);
        return new MemoryStream(Encoding.UTF8.GetBytes(markdown.ToString().TrimEnd() + "\n"));
    }

    /// <summary>A search result (a page) as a source item: its id, last edit as version, title and address.</summary>
    public static SourceItem Map(JsonElement page)
    {
        var id = page.GetProperty("id").GetString()!;
        var edited = page.TryGetProperty("last_edited_time", out var time) ? time.GetString() : null;
        return new SourceItem(new SourceItemRef(id, edited, ConnectorSupport.Date(edited)), TitleOf(page) + ".md")
        {
            MediaType = "text/markdown",
            Url = page.TryGetProperty("url", out var url) && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address) ? address : null,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["notion_parent"] = ParentOf(page) ?? string.Empty },
        };
    }

    /// <summary>A block as Markdown: headings, paragraphs, lists, to-dos, quotes, callouts, code, dividers, toggles, child pages, images and bookmarks.</summary>
    public static string Block(JsonElement block, int depth)
    {
        var type = block.GetProperty("type").GetString()!;
        var body = block.TryGetProperty(type, out var content) ? content : default;
        var text = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("rich_text", out var rich) ? RichText(rich) : string.Empty;
        var indent = new string(' ', depth * 2);
        return type switch
        {
            "heading_1" => $"# {text}\n\n",
            "heading_2" => $"## {text}\n\n",
            "heading_3" => $"### {text}\n\n",
            "paragraph" => text.Length == 0 ? string.Empty : $"{indent}{text}\n\n",
            "bulleted_list_item" or "toggle" => $"{indent}- {text}\n",
            "numbered_list_item" => $"{indent}1. {text}\n",
            "to_do" => $"{indent}- [{(body.TryGetProperty("checked", out var done) && done.GetBoolean() ? "x" : " ")}] {text}\n",
            "quote" => $"> {text}\n\n",
            "callout" => $"> {text}\n\n",
            "code" => $"```{(body.TryGetProperty("language", out var language) ? language.GetString() : string.Empty)}\n{text}\n```\n\n",
            "divider" => "---\n\n",
            "child_page" => $"{indent}- {body.GetProperty("title").GetString()}\n",
            "image" => $"![{(body.TryGetProperty("caption", out var caption) ? RichText(caption) : string.Empty)}]({FileUrl(body)})\n\n",
            "bookmark" or "embed" or "link_preview" => body.TryGetProperty("url", out var url) ? $"<{url.GetString()}>\n\n" : string.Empty,
            _ => text.Length == 0 ? string.Empty : $"{indent}{text}\n\n",
        };
    }

    /// <summary>Rich text as Markdown: bold, italic and code kept, links as links.</summary>
    public static string RichText(JsonElement parts)
    {
        var builder = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            var text = part.TryGetProperty("plain_text", out var plain) ? plain.GetString() ?? string.Empty : string.Empty;
            if (part.TryGetProperty("annotations", out var annotations))
            {
                if (annotations.TryGetProperty("code", out var code) && code.GetBoolean())
                {
                    text = $"`{text}`";
                }

                if (annotations.TryGetProperty("bold", out var bold) && bold.GetBoolean())
                {
                    text = $"**{text}**";
                }

                if (annotations.TryGetProperty("italic", out var italic) && italic.GetBoolean())
                {
                    text = $"*{text}*";
                }
            }

            if (part.TryGetProperty("href", out var href) && href.GetString() is { Length: > 0 } link)
            {
                text = $"[{text}]({link})";
            }

            builder.Append(text);
        }

        return builder.ToString();
    }

    /// <summary>A page property's value as text: titles, text, numbers, selections, dates, check boxes, addresses and people.</summary>
    public static string? PropertyText(JsonElement property)
    {
        var type = property.GetProperty("type").GetString()!;
        var value = property.TryGetProperty(type, out var given) ? given : default;
        return type switch
        {
            "title" or "rich_text" => value.ValueKind == JsonValueKind.Array ? RichText(value) : null,
            "number" => value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null,
            "select" or "status" => value.ValueKind == JsonValueKind.Object ? value.GetProperty("name").GetString() : null,
            "multi_select" => value.ValueKind == JsonValueKind.Array ? string.Join(", ", value.EnumerateArray().Select(option => option.GetProperty("name").GetString())) : null,
            "date" => value.ValueKind == JsonValueKind.Object ? value.GetProperty("start").GetString() + (value.TryGetProperty("end", out var end) && end.GetString() is { } to ? $" – {to}" : string.Empty) : null,
            "checkbox" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? (value.GetBoolean() ? "yes" : "no") : null,
            "url" or "email" or "phone_number" => value.ValueKind == JsonValueKind.String ? value.GetString() : null,
            "people" => value.ValueKind == JsonValueKind.Array ? string.Join(", ", value.EnumerateArray().Select(person => person.TryGetProperty("name", out var name) ? name.GetString() : null).OfType<string>()) : null,
            _ => null,
        };
    }

    private static string TitleOf(JsonElement page)
    {
        if (page.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (property.Value.GetProperty("type").GetString() == "title" && PropertyText(property.Value) is { Length: > 0 } title)
                {
                    return title;
                }
            }
        }

        return "Untitled";
    }

    private static string? ParentOf(JsonElement page) =>
        page.TryGetProperty("parent", out var parent) && parent.TryGetProperty("type", out var type) && parent.TryGetProperty(type.GetString()!, out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;

    private static string? FileUrl(JsonElement body) =>
        body.TryGetProperty("type", out var type) && body.TryGetProperty(type.GetString()!, out var file) && file.TryGetProperty("url", out var url) ? url.GetString() : null;

    private static List<ValidationIssue> Check(ConnectorSettings settings) =>
        settings.Text("apiEndpoint") is not null && settings.Address("apiEndpoint") is null ? [new("apiEndpoint", "The address is an http or https address.")] : [];

    private static string? Root(ConnectorSettings settings) => settings.Scoped("rootPageId") ?? settings.Text("rootPageId");

    private static Uri Api(ConnectorConfig config) =>
        new((new ConnectorSettings(config.Settings).Address("apiEndpoint")?.AbsoluteUri ?? "https://api.notion.com/v1/").TrimEnd('/') + "/");

    // The children of a block, written to the Markdown, with theirs to a depth.
    private async Task BlocksAsync(ConnectorConfig config, string parent, StringBuilder markdown, int depth, CancellationToken cancellationToken)
    {
        string? cursor = null;
        do
        {
            using var page = await GetAsync(config, $"blocks/{Uri.EscapeDataString(parent)}/children?page_size=100" + (cursor is null ? string.Empty : "&start_cursor=" + Uri.EscapeDataString(cursor)), cancellationToken).ConfigureAwait(false);
            foreach (var block in page.RootElement.GetProperty("results").EnumerateArray())
            {
                markdown.Append(Block(block, depth));
                if (depth < MaximumDepth && block.TryGetProperty("has_children", out var children) && children.GetBoolean() && block.GetProperty("type").GetString() != "child_page")
                {
                    await BlocksAsync(config, block.GetProperty("id").GetString()!, markdown, depth + 1, cancellationToken).ConfigureAwait(false);
                }
            }

            cursor = page.RootElement.TryGetProperty("has_more", out var more) && more.GetBoolean() && page.RootElement.TryGetProperty("next_cursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null);
    }

    private async Task<JsonDocument> SearchAsync(ConnectorConfig config, string? cursor, int pageSize, CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object>
        {
            ["filter"] = new { property = "object", value = "page" },
            ["sort"] = new { direction = "descending", timestamp = "last_edited_time" },
            ["page_size"] = pageSize,
        };
        if (cursor is not null)
        {
            body["start_cursor"] = cursor;
        }

        using var request = await RequestAsync(config, HttpMethod.Post, new Uri(Api(config), "search"), cancellationToken).ConfigureAwait(false);
        request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        return JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private async Task<JsonDocument> GetAsync(ConnectorConfig config, string relative, CancellationToken cancellationToken)
    {
        using var request = await RequestAsync(config, HttpMethod.Get, new Uri(Api(config), relative), cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, HttpMethod method, Uri address, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var token = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false)
            ?? throw new AuthenticationPortException("Give the integration's token.");
        var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation("Notion-Version", ApiVersion);
        return request;
    }
}

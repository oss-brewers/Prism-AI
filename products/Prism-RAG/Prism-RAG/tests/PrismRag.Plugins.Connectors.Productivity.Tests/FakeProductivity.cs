using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Web;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Connectors.Productivity.Tests;

/// <summary>
/// The APIs of Microsoft Graph, Google Drive, Confluence, Notion and GitHub in memory, over one store of items, for the
/// productivity connectors' tests: each item's content, version, time of change, deletion and the order of its changes;
/// pages of a set size; a token endpoint that gives and renews tokens; and a request that can be asked to wait.
/// </summary>
public sealed partial class FakeProductivity : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Item> _items = new(StringComparer.Ordinal);
    private long _sequence;
    private int _tokens;

    public FakeProductivity(string kind) => Kind = kind;

    /// <summary>Which API the store answers: graph, drive, confluence, notion or github.</summary>
    public string Kind { get; }

    public int PageSize { get; set; } = 2;

    public TimeSpan? ThrottleNext { get; set; }

    /// <summary>When set, the token endpoint refuses every grant, as for a revoked one.</summary>
    public bool RefuseGrants { get; set; }

    /// <summary>The forms the token endpoint received.</summary>
    public Collection<string> TokenRequests { get; } = [];

    public Collection<HttpRequestMessage> Requests { get; } = [];

    public DateTimeOffset Now { get; set; } = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public void Put(string id, string content, string? mimeType = null)
    {
        lock (_gate)
        {
            Now = Now.AddMinutes(1);
            var version = _items.TryGetValue(id, out var known) ? known.Version + 1 : 1;
            _items[id] = new Item(content, version, Now, false, ++_sequence, mimeType ?? "text/plain");
        }
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            Now = Now.AddMinutes(1);
            if (_items.TryGetValue(id, out var known))
            {
                _items[id] = known with { Deleted = true, Sequence = ++_sequence, Modified = Now };
            }
        }
    }

    public IGuardedHttpClientFactory Clients() => new Factory(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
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

            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            if (path.EndsWith("/token", StringComparison.Ordinal) || path.EndsWith("/access_tokens", StringComparison.Ordinal))
            {
                return Token(body);
            }

            return Kind switch
            {
                "graph" => Graph(path, query),
                "drive" => Drive(path, query),
                "confluence" => Confluence(path, query),
                "notion" => Notion(path, body),
                _ => GitHub(path),
            };
        }
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Text(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound);

    private static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private HttpResponseMessage Content(string id) => _items.TryGetValue(id, out var item) && !item.Deleted ? Text(item.Content) : NotFound();

    private List<KeyValuePair<string, Item>> Live => [.. _items.Where(entry => !entry.Value.Deleted).OrderBy(entry => entry.Key, StringComparer.Ordinal)];

    private HttpResponseMessage Token(string form)
    {
        TokenRequests.Add(form);
        if (RefuseGrants)
        {
            return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"invalid_grant"}""", Encoding.UTF8, "application/json") };
        }

        _tokens++;
        return Kind == "github"
            ? Json(new { token = $"ghs-{_tokens}", expires_at = Time(TimeProvider.System.GetUtcNow().AddHours(1)) })
            : Json(new { access_token = $"access-{_tokens}", refresh_token = $"refresh-{_tokens}", expires_in = 3600 });
    }

    private HttpResponseMessage Graph(string path, System.Collections.Specialized.NameValueCollection query)
    {
        if (path.EndsWith("/me", StringComparison.Ordinal))
        {
            return Json(new { userPrincipalName = "dana@contoso.example" });
        }

        if (path.EndsWith("/sites/contoso.sharepoint.com:/sites/Team", StringComparison.Ordinal))
        {
            return Json(new { id = "site-1" });
        }

        if (path.EndsWith("/sites/site-1/drives", StringComparison.Ordinal))
        {
            return Json(new { value = new[] { new { id = "drive-9", name = "Archive" }, new { id = "drive-1", name = "Documents" } } });
        }

        var content = ContentPattern().Match(path);
        if (content.Success)
        {
            return Content(content.Groups["id"].Value);
        }

        if (!path.EndsWith("/root/delta", StringComparison.Ordinal))
        {
            return NotFound();
        }

        var since = long.Parse(query["token"] ?? "0", CultureInfo.InvariantCulture);
        var skip = int.Parse(query["skip"] ?? "0", CultureInfo.InvariantCulture);
        var changes = _items.Where(entry => entry.Value.Sequence > since).OrderBy(entry => entry.Value.Sequence).ToList();
        var page = changes.Skip(skip).Take(PageSize).ToList();
        var basePath = "https://graph.example" + path;
        var answer = new Dictionary<string, object>
        {
            ["value"] = page.Select(entry => entry.Value.Deleted
                ? (object)new Dictionary<string, object> { ["id"] = entry.Key, ["deleted"] = new { state = "deleted" } }
                : new Dictionary<string, object>
                {
                    ["id"] = entry.Key,
                    ["name"] = entry.Key + ".txt",
                    ["file"] = new { mimeType = entry.Value.MimeType },
                    ["cTag"] = $"c-{entry.Value.Version}",
                    ["eTag"] = $"e-{entry.Value.Version}",
                    ["size"] = Encoding.UTF8.GetByteCount(entry.Value.Content),
                    ["lastModifiedDateTime"] = Time(entry.Value.Modified),
                    ["createdDateTime"] = Time(entry.Value.Modified),
                    ["webUrl"] = $"https://contoso.example/{entry.Key}",
                    ["parentReference"] = new { path = "/drive/root:/Shared%20Docs" },
                    ["lastModifiedBy"] = new { user = new { displayName = "Dana" } },
                }).ToList(),
        };
        if (skip + page.Count < changes.Count)
        {
            answer["@odata.nextLink"] = $"{basePath}?token={since}&skip={skip + page.Count}";
        }
        else
        {
            answer["@odata.deltaLink"] = $"{basePath}?token={_sequence}";
        }

        // The root folder, which the connector leaves out, comes first in a full delta.
        if (since == 0 && skip == 0)
        {
            ((List<object>)answer["value"]).Insert(0, new Dictionary<string, object> { ["id"] = "root", ["root"] = new { }, ["folder"] = new { childCount = 1 } });
        }

        return Json(answer);
    }

    private static object DriveFile(string id, Item item) => new Dictionary<string, object>
    {
        ["id"] = id,
        ["name"] = id,
        ["mimeType"] = item.MimeType,
        ["modifiedTime"] = Time(item.Modified),
        ["version"] = item.Version.ToString(CultureInfo.InvariantCulture),
        ["size"] = Encoding.UTF8.GetByteCount(item.Content).ToString(CultureInfo.InvariantCulture),
        ["webViewLink"] = $"https://drive.example/file/{id}",
        ["parents"] = new[] { "folder-1" },
        ["lastModifyingUser"] = new { displayName = "Dana" },
        ["trashed"] = false,
        ["permissions"] = new object[]
        {
            new { type = "user", emailAddress = "Dana@Example.com", role = "owner" },
            new { type = "group", emailAddress = "team@example.com", role = "reader" },
        },
    };

    private HttpResponseMessage Drive(string path, System.Collections.Specialized.NameValueCollection query)
    {
        const string files = "/drive/v3/files";
        if (path.EndsWith("/about", StringComparison.Ordinal))
        {
            return Json(new { user = new { emailAddress = "dana@example.com" } });
        }

        if (path.EndsWith("/changes/startPageToken", StringComparison.Ordinal))
        {
            return Json(new { startPageToken = _sequence.ToString(CultureInfo.InvariantCulture) });
        }

        if (path.EndsWith("/changes", StringComparison.Ordinal))
        {
            var token = (query["pageToken"] ?? "0").Split(':');
            var since = long.Parse(token[0], CultureInfo.InvariantCulture);
            var skip = token.Length > 1 ? int.Parse(token[1], CultureInfo.InvariantCulture) : 0;
            var changes = _items.Where(entry => entry.Value.Sequence > since).OrderBy(entry => entry.Value.Sequence).ToList();
            var page = changes.Skip(skip).Take(PageSize).ToList();
            var answer = new Dictionary<string, object>
            {
                ["changes"] = page.Select(entry => entry.Value.Deleted
                    ? (object)new { fileId = entry.Key, removed = true }
                    : new { fileId = entry.Key, removed = false, file = DriveFile(entry.Key, entry.Value) }).ToList(),
            };
            if (skip + page.Count < changes.Count)
            {
                answer["nextPageToken"] = $"{since}:{skip + page.Count}";
            }
            else
            {
                answer["newStartPageToken"] = _sequence.ToString(CultureInfo.InvariantCulture);
            }

            return Json(answer);
        }

        if (path == files)
        {
            var skip = int.Parse(query["pageToken"] ?? "0", CultureInfo.InvariantCulture);
            var live = Live;
            var page = live.Skip(skip).Take(PageSize).ToList();
            var answer = new Dictionary<string, object> { ["files"] = page.Select(entry => DriveFile(entry.Key, entry.Value)).ToList() };
            if (skip + page.Count < live.Count)
            {
                answer["nextPageToken"] = (skip + page.Count).ToString(CultureInfo.InvariantCulture);
            }

            return Json(answer);
        }

        var rest = path[(files.Length + 1)..];
        if (rest.EndsWith("/export", StringComparison.Ordinal))
        {
            var id = rest[..^"/export".Length];
            return _items.TryGetValue(id, out var item) ? Text($"exported as {query["mimeType"]}: {item.Content}") : NotFound();
        }

        if (query["alt"] == "media")
        {
            return Content(rest);
        }

        return _items.TryGetValue(rest, out var file) ? Json(new { mimeType = file.MimeType }) : NotFound();
    }

    private HttpResponseMessage Confluence(string path, System.Collections.Specialized.NameValueCollection query)
    {
        if (path.EndsWith("/rest/api/content/search", StringComparison.Ordinal))
        {
            var cql = query["cql"] ?? string.Empty;
            var since = SinceCql().Match(cql) is { Success: true } match ? DateTimeOffset.ParseExact(match.Groups["at"].Value, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal) : DateTimeOffset.MinValue;
            var start = int.Parse(query["start"] ?? "0", CultureInfo.InvariantCulture);
            var limit = Math.Min(int.Parse(query["limit"] ?? "25", CultureInfo.InvariantCulture), PageSize);
            var found = Live.Where(entry => entry.Value.Modified >= since).OrderBy(entry => entry.Value.Modified).ToList();
            var page = found.Skip(start).Take(limit).ToList();
            var answer = new Dictionary<string, object>
            {
                ["results"] = page.Select(entry => new Dictionary<string, object>
                {
                    ["id"] = entry.Key,
                    ["type"] = "page",
                    ["title"] = $"Title of {entry.Key}",
                    ["version"] = new { number = entry.Value.Version, when = Time(entry.Value.Modified), by = new { displayName = "Dana" } },
                    ["space"] = new { key = "DOC" },
                    ["_links"] = new { webui = $"/spaces/DOC/pages/{entry.Key}" },
                }).ToList(),
                ["_links"] = start + page.Count < found.Count ? new { next = "/more" } : (object)new { },
            };
            return Json(answer);
        }

        var id = path[(path.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
        return _items.TryGetValue(id, out var item) && !item.Deleted
            ? Json(new { title = $"Title of {id}", body = new { storage = new { value = $"<p>{item.Content}</p>" } } })
            : NotFound();
    }

    private HttpResponseMessage Notion(string path, string body)
    {
        if (path.EndsWith("/search", StringComparison.Ordinal))
        {
            using var request = JsonDocument.Parse(body);
            var start = request.RootElement.TryGetProperty("start_cursor", out var cursor) ? int.Parse(cursor.GetString()!, CultureInfo.InvariantCulture) : 0;
            var found = Live.OrderByDescending(entry => entry.Value.Modified).ToList();
            var page = found.Skip(start).Take(PageSize).ToList();
            var more = start + page.Count < found.Count;
            return Json(new Dictionary<string, object?>
            {
                ["results"] = page.Select(entry => NotionPage(entry.Key, entry.Value)).ToList(),
                ["has_more"] = more,
                ["next_cursor"] = more ? (start + page.Count).ToString(CultureInfo.InvariantCulture) : null,
            });
        }

        if (path.Contains("/pages/", StringComparison.Ordinal))
        {
            var id = path[(path.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
            return _items.TryGetValue(id, out var item) ? Json(NotionPage(id, item)) : NotFound();
        }

        var blocks = BlocksPattern().Match(path);
        if (blocks.Success && _items.TryGetValue(blocks.Groups["id"].Value, out var parent))
        {
            return Json(new
            {
                results = new object[]
                {
                    new { id = "b1", type = "heading_2", heading_2 = new { rich_text = new[] { new { plain_text = "Section" } } }, has_children = false },
                    new { id = "b2", type = "paragraph", paragraph = new { rich_text = new[] { new { plain_text = parent.Content } } }, has_children = false },
                },
                has_more = false,
            });
        }

        return NotFound();
    }

    private static object NotionPage(string id, Item item) => new Dictionary<string, object>
    {
        ["id"] = id,
        ["object"] = "page",
        ["last_edited_time"] = Time(item.Modified),
        ["url"] = $"https://notion.example/{id}",
        ["parent"] = new { type = "workspace", workspace = true },
        ["properties"] = new Dictionary<string, object>
        {
            ["Name"] = new { type = "title", title = new[] { new { plain_text = $"Title of {id}" } } },
            ["Status"] = new { type = "select", select = new { name = "Done" } },
        },
    };

    private HttpResponseMessage GitHub(string path)
    {
        const string repository = "/repos/octo/docs";
        if (path == repository)
        {
            return Json(new { default_branch = "main" });
        }

        if (path == repository + "/git/trees/main")
        {
            return Json(new
            {
                tree = Live.Select(entry => (object)new { path = $"docs/{entry.Key}.md", type = "blob", sha = $"sha-{entry.Key}-{entry.Value.Version}", size = Encoding.UTF8.GetByteCount(entry.Value.Content) })
                    .Append(new { path = "docs", type = "tree", sha = "tree-sha", size = 0 })
                    .Append(new { path = "image.png", type = "blob", sha = "png-sha", size = 10 }).ToList(),
            });
        }

        if (path.StartsWith(repository + "/contents/docs/", StringComparison.Ordinal))
        {
            return Content(path[(repository + "/contents/docs/").Length..^".md".Length]);
        }

        if (path == repository + "/issues")
        {
            return Json(new object[]
            {
                new { number = 2, title = "Fix the index", state = "open", updated_at = "2026-12-03T10:00:00Z", html_url = "https://github.com/octo/docs/pull/2", user = new { login = "dana" }, pull_request = new { url = "x" } },
                new { number = 1, title = "Typo", state = "closed", updated_at = "2026-12-01T10:00:00Z", html_url = "https://github.com/octo/docs/issues/1", user = new { login = "lee" } },
            });
        }

        if (path == repository + "/issues/1")
        {
            return Json(new { number = 1, title = "Typo", state = "closed", created_at = "2026-11-30T10:00:00Z", body = "There is a typo.", user = new { login = "lee" } });
        }

        if (path == repository + "/issues/1/comments")
        {
            return Json(new object[] { new { body = "Fixed.", created_at = "2026-12-01T10:00:00Z", user = new { login = "dana" } } });
        }

        return NotFound();
    }

    [GeneratedRegex("/items/(?<id>[^/]+)/content$")]
    private static partial Regex ContentPattern();

    [GeneratedRegex("lastmodified >= \"(?<at>[^\"]+)\"")]
    private static partial Regex SinceCql();

    [GeneratedRegex("/blocks/(?<id>[^/]+)/children$")]
    private static partial Regex BlocksPattern();

    private sealed record Item(string Content, int Version, DateTimeOffset Modified, bool Deleted, long Sequence, string MimeType);

    private sealed class Factory(FakeProductivity api) : IGuardedHttpClientFactory
    {
        public OutboundHttpOptions Options { get; } = new();

        public HttpClient CreateClient(string purpose) => new(api, disposeHandler: false);
    }
}

/// <summary>The fixture of a productivity connector's kit over the fake APIs, with the credential it signs in with.</summary>
public abstract class ProductivityFixture : Conformance.ConnectorFixture
{
    protected ProductivityFixture(string kind, string settings, ConnectorAuthMethod method, string secret)
    {
        Api = new FakeProductivity(kind);
        Secrets = new InMemorySecretStore();
        Credential = new ConnectorCredential(method, Secrets.StoreAsync(SecretScope.Platform, "connector", secret, CancellationToken.None).GetAwaiter().GetResult())
        {
            ExpiresAt = Api.Now,
        };
        Config = new ConnectorConfig(JsonElement.Parse(settings).Clone()) { Credential = Credential };
    }

    public FakeProductivity Api { get; }

    public InMemorySecretStore Secrets { get; }

    public ConnectorCredential Credential { get; }

    public override ConnectorConfig Config { get; }

    public override Task AddAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Api.Put(externalId, content);
        return Task.CompletedTask;
    }

    public override Task ChangeAsync(string externalId, string content, CancellationToken cancellationToken)
    {
        Api.Put(externalId, content);
        return Task.CompletedTask;
    }

    public override Task DeleteAsync(string externalId, CancellationToken cancellationToken)
    {
        Api.Delete(externalId);
        return Task.CompletedTask;
    }

    public override Task<bool> ThrottleNextAsync(CancellationToken cancellationToken)
    {
        Api.ThrottleNext = TimeSpan.FromSeconds(5);
        return Task.FromResult(true);
    }

    /// <summary>OAuth token material, as the platform keeps it, renewable at the fake's token endpoint.</summary>
    protected static string Material(Uri tokenUri) =>
        JsonSerializer.Serialize(new { access_token = "access-0", refresh_token = "refresh-0", client_id = "client-1", token_uri = tokenUri.AbsoluteUri });
}

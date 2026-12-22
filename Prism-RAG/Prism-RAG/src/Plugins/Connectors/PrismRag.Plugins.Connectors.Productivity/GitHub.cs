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
/// A GitHub repository (FR-CON-010; plugin <c>connector.github</c>): the files of a branch whose extensions it reads
/// (by the branch's tree, a file's blob hash its version, so an unchanged file is not fetched again), and its issues and
/// pull requests, each a Markdown document with its comments, its time of change its version. It signs in with a token,
/// or as a GitHub App installation, whose token it makes from the app's private key; a public repository needs neither.
/// A call the rate limit refuses waits until the limit resets.
/// </summary>
public sealed class GitHubConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "github";

    /// <summary>The file extensions read when the source names none.</summary>
    public static readonly IReadOnlyList<string> DefaultExtensions = [".md", ".mdx", ".txt", ".rst", ".adoc", ".html", ".pdf", ".docx"];

    private const long MaximumFileBytes = 10 * 1024 * 1024;

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));
    private readonly AppTokenCache _appTokens = new(clock);

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "GitHub",
        AuthMethods = [ConnectorAuthMethod.ApiKey, ConnectorAuthMethod.ServiceAccount, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["owner","repository"],"properties":{
              "owner":{"type":"string","maxLength":100},"repository":{"type":"string","maxLength":100},
              "branch":{"type":"string","maxLength":250,"description":"The branch read; the repository's default when not given."},
              "extensions":{"type":"array","items":{"type":"string"},"description":"The extensions of the files read; Markdown, text, HTML, PDF and Word when not given."},
              "files":{"type":"boolean","description":"Whether the files are read; true when not given."},
              "issues":{"type":"boolean","description":"Whether the issues and pull requests are read; true when not given."},
              "apiEndpoint":{"type":"string","maxLength":500,"description":"The API's address; https://api.github.com/ when not given, or GitHub Enterprise's."},
              "scope":{"type":"object","properties":{"path":{"type":"string","description":"Only the files under this folder."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            using var _ = await GetJsonAsync(config, Repository(config), cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = await ListAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(items.ToAsyncEnumerable(), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var item in await ListAsync(request.Config, cancellationToken).ConfigureAwait(false))
        {
            yield return item.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        var repository = Repository(config);
        if (item.ExternalId.StartsWith("file/", StringComparison.Ordinal))
        {
            var path = string.Join('/', item.ExternalId["file/".Length..].Split('/').Select(Uri.EscapeDataString));
            using var request = await RequestAsync(config, $"{repository}/contents/{path}?ref={Uri.EscapeDataString(await BranchAsync(config, cancellationToken).ConfigureAwait(false))}", cancellationToken).ConfigureAwait(false);
            request.Headers.Accept.Clear();
            request.Headers.Accept.ParseAdd("application/vnd.github.raw");
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            var buffer = new MemoryStream();
            await response.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            buffer.Position = 0;
            return buffer;
        }

        var number = item.ExternalId[(item.ExternalId.IndexOf('/', StringComparison.Ordinal) + 1)..];
        using var issue = await GetJsonAsync(config, $"{repository}/issues/{number}", cancellationToken).ConfigureAwait(false);
        using var comments = await GetJsonAsync(config, $"{repository}/issues/{number}/comments?per_page=100", cancellationToken).ConfigureAwait(false);
        return new MemoryStream(Encoding.UTF8.GetBytes(IssueMarkdown(issue.RootElement, comments.RootElement)));
    }

    /// <summary>An issue or pull request with its comments as Markdown.</summary>
    public static string IssueMarkdown(JsonElement issue, JsonElement comments)
    {
        var markdown = new StringBuilder();
        var kind = issue.TryGetProperty("pull_request", out _) ? "Pull request" : "Issue";
        markdown.Append("# ").Append(issue.GetProperty("title").GetString()).Append(" (#").Append(issue.GetProperty("number").GetRawText()).Append(")\n\n");
        markdown.Append('*').Append(kind).Append(" by ").Append(Login(issue)).Append(", ").Append(issue.GetProperty("state").GetString()).Append(", opened ").Append(issue.GetProperty("created_at").GetString()).Append("*\n\n");
        if (issue.TryGetProperty("body", out var body) && body.GetString() is { Length: > 0 } text)
        {
            markdown.Append(text.Trim()).Append("\n\n");
        }

        if (comments.ValueKind == JsonValueKind.Array && comments.GetArrayLength() > 0)
        {
            markdown.Append("## Comments\n\n");
            foreach (var comment in comments.EnumerateArray())
            {
                markdown.Append("**").Append(Login(comment)).Append("** (").Append(comment.GetProperty("created_at").GetString()).Append("):\n\n")
                    .Append((comment.GetProperty("body").GetString() ?? string.Empty).Trim()).Append("\n\n");
            }
        }

        return markdown.ToString().TrimEnd() + "\n";
    }

    private static string Login(JsonElement value) => value.TryGetProperty("user", out var user) && user.TryGetProperty("login", out var login) ? login.GetString() ?? "someone" : "someone";

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        if (settings.Text("owner") is null)
        {
            issues.Add(new("owner", "Name the repository's owner."));
        }

        if (settings.Text("repository") is null)
        {
            issues.Add(new("repository", "Name the repository."));
        }

        if (settings.Text("apiEndpoint") is not null && settings.Address("apiEndpoint") is null)
        {
            issues.Add(new("apiEndpoint", "The address is an http or https address."));
        }

        return issues;
    }

    private static Uri Api(ConnectorConfig config) =>
        new((new ConnectorSettings(config.Settings).Address("apiEndpoint")?.AbsoluteUri ?? "https://api.github.com/").TrimEnd('/') + "/");

    private static string Repository(ConnectorConfig config)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        return $"repos/{Uri.EscapeDataString(settings.Text("owner")!)}/{Uri.EscapeDataString(settings.Text("repository")!)}";
    }

    private async Task<string> BranchAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        if (new ConnectorSettings(config.Settings).Text("branch") is { } branch)
        {
            return branch;
        }

        using var repository = await GetJsonAsync(config, Repository(config), cancellationToken).ConfigureAwait(false);
        return repository.RootElement.GetProperty("default_branch").GetString()!;
    }

    // The files of the branch and the issues and pull requests, in id order.
    private async Task<List<SourceItem>> ListAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        var repository = Repository(config);
        var items = new List<SourceItem>();
        var web = new Uri($"https://github.com/{settings.Text("owner")}/{settings.Text("repository")}/");
        if (settings.Flag("files", true))
        {
            var branch = await BranchAsync(config, cancellationToken).ConfigureAwait(false);
            var extensions = settings.Element("extensions") is { ValueKind: JsonValueKind.Array } given
                ? [.. given.EnumerateArray().Select(extension => extension.GetString()).OfType<string>()]
                : DefaultExtensions.ToList();
            var folder = settings.Scoped("path")?.Trim('/');
            using var tree = await GetJsonAsync(config, $"{repository}/git/trees/{Uri.EscapeDataString(branch)}?recursive=1", cancellationToken).ConfigureAwait(false);
            foreach (var entry in tree.RootElement.GetProperty("tree").EnumerateArray())
            {
                var path = entry.GetProperty("path").GetString()!;
                var size = entry.TryGetProperty("size", out var bytes) ? bytes.GetInt64() : 0;
                if (entry.GetProperty("type").GetString() != "blob" || size > MaximumFileBytes
                    || !extensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    || (folder is { Length: > 0 } && !path.StartsWith(folder + "/", StringComparison.Ordinal)))
                {
                    continue;
                }

                items.Add(new SourceItem(new SourceItemRef("file/" + path, entry.GetProperty("sha").GetString()), ConnectorSupport.NameOf(path))
                {
                    Length = size,
                    Path = ConnectorSupport.FolderOf(path),
                    Url = new Uri(web, $"blob/{Uri.EscapeDataString(branch)}/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}"),
                    Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["branch"] = branch },
                });
            }
        }

        if (settings.Flag("issues", true))
        {
            for (var page = 1; ; page++)
            {
                using var issues = await GetJsonAsync(config, $"{repository}/issues?state=all&per_page=100&page={page.ToString(CultureInfo.InvariantCulture)}", cancellationToken).ConfigureAwait(false);
                var count = 0;
                foreach (var issue in issues.RootElement.EnumerateArray())
                {
                    count++;
                    var kind = issue.TryGetProperty("pull_request", out _) ? "pull" : "issue";
                    var number = issue.GetProperty("number").GetRawText();
                    var updated = issue.GetProperty("updated_at").GetString();
                    items.Add(new SourceItem(new SourceItemRef($"{kind}/{number}", updated, ConnectorSupport.Date(updated)), $"#{number} {issue.GetProperty("title").GetString()}.md")
                    {
                        MediaType = "text/markdown",
                        Url = issue.TryGetProperty("html_url", out var html) && Uri.TryCreate(html.GetString(), UriKind.Absolute, out var address) ? address : null,
                        Path = kind == "pull" ? "/pulls" : "/issues",
                        Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["author"] = Login(issue), ["state"] = issue.GetProperty("state").GetString() ?? string.Empty },
                    });
                }

                if (count < 100)
                {
                    break;
                }
            }
        }

        items.Sort((left, right) => string.CompareOrdinal(left.Reference.ExternalId, right.Reference.ExternalId));
        return items;
    }

    private async Task<JsonDocument> GetJsonAsync(ConnectorConfig config, string relative, CancellationToken cancellationToken)
    {
        using var request = await RequestAsync(config, relative, cancellationToken).ConfigureAwait(false);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, string relative, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api(config), relative));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        if (await TokenAsync(config, cancellationToken).ConfigureAwait(false) is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }

    // A call, with GitHub's rate limit (403 or 429 with no calls remaining) told as the source asking to wait until it resets.
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        try
        {
            response = await _client.Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw GuardedHttpServiceCollectionExtensions.Failure(failure, "GitHub");
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                && (response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining) && remaining.FirstOrDefault() == "0" || response.Headers.RetryAfter is not null))
            {
                var wait = response.Headers.RetryAfter is not null
                    ? ConnectorHttp.RetryAfterOf(response, clock)
                    : response.Headers.TryGetValues("x-ratelimit-reset", out var reset) && long.TryParse(reset.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                        ? TimeSpan.FromSeconds(Math.Max(1, seconds - clock.GetUtcNow().ToUnixTimeSeconds()))
                        : ConnectorHttp.DefaultRetryAfter;
                throw new ThrottledPortException("GitHub's rate limit is spent until it resets.", wait);
            }

            throw ConnectorHttp.FailureOf(response, "GitHub", clock);
        }
    }

    // The token: one given, or an installation's, made from the app's private key; none for a public repository.
    private async Task<string?> TokenAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);
        if (secret is null || config.Credential!.Method != ConnectorAuthMethod.ServiceAccount)
        {
            return secret;
        }

        JsonElement key;
        try
        {
            key = JsonDocument.Parse(secret).RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new AuthenticationPortException("The app's credentials are a JSON object of appId, installationId and privateKey.");
        }

        var appId = OAuthTokens.Required(key, "appId");
        var installation = OAuthTokens.Required(key, "installationId");
        var pem = OAuthTokens.Required(key, "privateKey");
        return await _appTokens.GetAsync($"{appId}|{installation}", async () =>
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var jwt = OAuthTokens.SignRs256(new Dictionary<string, object>(StringComparer.Ordinal) { ["iat"] = now - 60, ["exp"] = now + 540, ["iss"] = appId }, pem);
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Api(config), $"app/installations/{Uri.EscapeDataString(installation)}/access_tokens"));
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            var expires = ConnectorSupport.Date(answer.RootElement.TryGetProperty("expires_at", out var at) ? at.GetString() : null) ?? clock.GetUtcNow().AddHours(1);
            return (answer.RootElement.GetProperty("token").GetString()!, (int)Math.Max(60, (expires - clock.GetUtcNow()).TotalSeconds));
        }, cancellationToken).ConfigureAwait(false);
    }
}

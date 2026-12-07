using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Productivity;

/// <summary>
/// The files of Google Drive (FR-CON-010; plugin <c>connector.google-drive</c>): every file the account can read, or
/// those directly in a folder. The first sync lists the files and keeps the changes feed's start token; each later
/// one reads the changes since, deletions and files moved to the bin included. Google's own documents, spreadsheets and
/// presentations are exported as Word, Excel and PowerPoint files. It signs in with OAuth (an installed-app client,
/// whose secret Google does not treat as confidential) or a service account, which may act for a user of its domain.
/// </summary>
public sealed class GoogleDriveConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector, IOAuthConnector
{
    /// <summary>The connector's id.</summary>
    public const string Id = "google-drive";

    /// <summary>The scope the tokens are asked for.</summary>
    public const string ReadScope = "https://www.googleapis.com/auth/drive.readonly";

    private const string Fields = "id,name,mimeType,modifiedTime,size,version,webViewLink,parents,trashed,lastModifyingUser(displayName),permissions(type,emailAddress,domain,role)";

    private static readonly Dictionary<string, (string MediaType, string Extension)> _exports = new(StringComparer.Ordinal)
    {
        ["application/vnd.google-apps.document"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx"),
        ["application/vnd.google-apps.spreadsheet"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", ".xlsx"),
        ["application/vnd.google-apps.presentation"] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", ".pptx"),
        ["application/vnd.google-apps.drawing"] = ("application/pdf", ".pdf"),
    };

    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));
    private readonly AppTokenCache _appTokens = new(clock);

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Google Drive",
        AuthMethods = [ConnectorAuthMethod.OAuth, ConnectorAuthMethod.ServiceAccount],
        Capabilities = ConnectorCapabilities.IncrementalCursor | ConnectorCapabilities.DeletionDetection | ConnectorCapabilities.Permissions,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "clientId":{"type":"string","maxLength":200,"description":"The OAuth client id, for signing in as a user."},
              "clientSecret":{"type":"string","maxLength":200,"description":"The installed-app client's secret, which Google does not treat as confidential."},
              "folderId":{"type":"string","maxLength":200,"description":"Only the files directly in this folder."},
              "subject":{"type":"string","maxLength":320,"description":"The user a service account acts for, with domain-wide delegation."},
              "apiEndpoint":{"type":"string","maxLength":500,"description":"The Drive API's address; https://www.googleapis.com/drive/v3/ when not given."},
              "tokenEndpoint":{"type":"string","maxLength":500,"description":"The token endpoint; https://oauth2.googleapis.com/token when not given."},
              "scope":{"type":"object","properties":{"folderId":{"type":"string","description":"A link's own folder."}}}}}
            """),
    };

    /// <inheritdoc />
    public OAuthDescriptor OAuth { get; } = new(
        new Uri("https://accounts.google.com/o/oauth2/v2/auth?access_type=offline&prompt=consent"),
        new Uri("https://oauth2.googleapis.com/token"),
        [ReadScope]);

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            using var _ = await GetAsync(config, "about?fields=user(emailAddress)", cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var config = request.Config;
        var folder = Folder(new ConnectorSettings(config.Settings));
        var checkpoint = request.Checkpoint;
        if (checkpoint is null || checkpoint.StartsWith("list:", StringComparison.Ordinal))
        {
            // A full listing, after which the changes feed takes over from the token kept at its start.
            string start;
            string? page = null;
            if (checkpoint is null)
            {
                using var token = await GetAsync(config, "changes/startPageToken", cancellationToken).ConfigureAwait(false);
                start = token.RootElement.GetProperty("startPageToken").GetString()!;
            }
            else
            {
                var parts = checkpoint["list:".Length..].Split('|');
                (start, page) = (parts[0], parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
            }

            while (true)
            {
                var query = Uri.EscapeDataString(folder is null ? "trashed = false" : $"'{folder.Replace("'", "\\'", StringComparison.Ordinal)}' in parents and trashed = false");
                using var listing = await GetAsync(config, $"files?pageSize=200&q={query}&fields=nextPageToken,files({Fields})" + (page is null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(page)), cancellationToken).ConfigureAwait(false);
                var items = listing.RootElement.TryGetProperty("files", out var files) ? files.EnumerateArray().Select(file => Map(file, folder)).OfType<SourceItem>().ToList() : [];
                page = listing.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
                if (page is null)
                {
                    yield return new SourceBatch(items, "changes:" + start);
                    yield break;
                }

                yield return new SourceBatch(items, $"list:{start}|{page}");
            }
        }

        var changes = checkpoint["changes:".Length..];
        while (true)
        {
            using var answer = await GetAsync(config, $"changes?pageSize=200&pageToken={Uri.EscapeDataString(changes)}&fields=nextPageToken,newStartPageToken,changes(fileId,removed,file({Fields}))", cancellationToken).ConfigureAwait(false);
            var items = new List<SourceItem>();
            foreach (var change in answer.RootElement.GetProperty("changes").EnumerateArray())
            {
                var id = change.GetProperty("fileId").GetString()!;
                var file = change.TryGetProperty("file", out var given) ? given : default;
                if ((change.TryGetProperty("removed", out var removed) && removed.GetBoolean()) || (file.ValueKind == JsonValueKind.Object && file.TryGetProperty("trashed", out var trashed) && trashed.GetBoolean()))
                {
                    items.Add(new SourceItem(new SourceItemRef(id), id) { IsDeleted = true });
                }
                else if (file.ValueKind == JsonValueKind.Object && Map(file, folder) is { } mapped)
                {
                    items.Add(mapped);
                }
            }

            if (answer.RootElement.TryGetProperty("nextPageToken", out var next) && next.GetString() is { } following)
            {
                changes = following;
                yield return new SourceBatch(items, "changes:" + following);
                continue;
            }

            yield return new SourceBatch(items, "changes:" + (answer.RootElement.TryGetProperty("newStartPageToken", out var fresh) ? fresh.GetString() : changes));
            yield break;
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
        string mediaType;
        using (var file = await GetAsync(config, $"files/{id}?fields=mimeType", cancellationToken).ConfigureAwait(false))
        {
            mediaType = file.RootElement.GetProperty("mimeType").GetString()!;
        }

        var relative = _exports.TryGetValue(mediaType, out var export) ? $"files/{id}/export?mimeType={Uri.EscapeDataString(export.MediaType)}" : $"files/{id}?alt=media";
        using var request = await RequestAsync(config, new Uri(Api(config), relative), cancellationToken).ConfigureAwait(false);
        return await ConnectorSupport.StreamAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ConnectorCredential> ExchangeAsync(OAuthCallback callback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var settings = new ConnectorSettings(callback.Config?.Settings ?? default);
        var clientId = settings.Text("clientId") ?? throw new AuthenticationPortException("The data source names no client id.");
        var credential = await OAuthTokens.ExchangeAsync(_client.Value, TokenEndpoint(settings), callback, clientId, settings.Text("clientSecret"), clock, cancellationToken).ConfigureAwait(false);
        using var about = new HttpRequestMessage(HttpMethod.Get, new Uri(Api(callback.Config!), "about?fields=user(emailAddress)"));
        about.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OAuthTokens.AccessToken(credential.Secret.Value));
        using var user = JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, about, clock, cancellationToken).ConfigureAwait(false));
        return credential with { Account = user.RootElement.GetProperty("user").TryGetProperty("emailAddress", out var email) ? email.GetString() : null };
    }

    /// <inheritdoc />
    public Task<ConnectorCredential> RefreshAsync(ConnectorCredential credential, CancellationToken cancellationToken) =>
        OAuthTokens.RefreshAsync(_client.Value, secrets, credential, clock, cancellationToken);

    /// <summary>A Drive file as a source item; a Google file that cannot be exported, or a folder, is not one.</summary>
    public static SourceItem? Map(JsonElement file, string? folder)
    {
        var id = file.GetProperty("id").GetString()!;
        var mediaType = file.TryGetProperty("mimeType", out var mime) ? mime.GetString() ?? string.Empty : string.Empty;
        string? exportExtension = null;
        if (mediaType.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal))
        {
            if (!_exports.TryGetValue(mediaType, out var export))
            {
                return null;
            }

            (mediaType, exportExtension) = export;
        }

        if (folder is not null && !(file.TryGetProperty("parents", out var parents) && parents.EnumerateArray().Any(parent => parent.GetString() == folder)))
        {
            return null;
        }

        var modified = file.TryGetProperty("modifiedTime", out var time) ? time.GetString() : null;
        var name = file.TryGetProperty("name", out var given) ? given.GetString() ?? id : id;
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (file.TryGetProperty("lastModifyingUser", out var user) && user.TryGetProperty("displayName", out var author) && author.GetString() is { } who)
        {
            metadata["author"] = who;
        }

        return new SourceItem(new SourceItemRef(id, file.TryGetProperty("version", out var version) ? version.GetString() : modified, ConnectorSupport.Date(modified)), exportExtension is null ? name : name + exportExtension)
        {
            MediaType = mediaType,
            Length = file.TryGetProperty("size", out var size) && long.TryParse(size.GetString(), out var length) ? length : null,
            Url = file.TryGetProperty("webViewLink", out var link) && Uri.TryCreate(link.GetString(), UriKind.Absolute, out var url) ? url : null,
            Metadata = metadata,
            AllowedPrincipals = PrincipalsOf(file),
        };
    }

    /// <summary>
    /// Who may read a file (FR-CON-011): every permission of it, whatever its role, as a user or group by address, a domain,
    /// or anyone. Drive lists a file's permissions for those who may share it, and not for files of a shared drive; a file
    /// whose permissions are not listed reports none.
    /// </summary>
    public static IReadOnlyList<string> PrincipalsOf(JsonElement file)
    {
        if (!file.TryGetProperty("permissions", out var permissions) || permissions.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var principals = new List<string>();
        foreach (var permission in permissions.EnumerateArray())
        {
            var type = permission.TryGetProperty("type", out var given) ? given.GetString() : null;
            var email = permission.TryGetProperty("emailAddress", out var address) ? address.GetString() : null;
            var domain = permission.TryGetProperty("domain", out var named) ? named.GetString() : null;
            switch (type)
            {
                case "user" when !string.IsNullOrWhiteSpace(email):
                    principals.Add(SourcePrincipals.User(email));
                    break;
                case "group" when !string.IsNullOrWhiteSpace(email):
                    principals.Add(SourcePrincipals.Group(email));
                    break;
                case "domain" when !string.IsNullOrWhiteSpace(domain):
                    principals.Add(SourcePrincipals.Domain(domain));
                    break;
                case "anyone":
                    principals.Add(SourcePrincipals.Anyone);
                    break;
                default:
                    break;
            }
        }

        return [.. principals.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        foreach (var name in new[] { "apiEndpoint", "tokenEndpoint" })
        {
            if (settings.Text(name) is not null && settings.Address(name) is null)
            {
                issues.Add(new(name, "The address is an http or https address."));
            }
        }

        return issues;
    }

    private static string? Folder(ConnectorSettings settings) => settings.Scoped("folderId") ?? settings.Text("folderId");

    private static Uri Api(ConnectorConfig config) =>
        new((new ConnectorSettings(config.Settings).Address("apiEndpoint")?.AbsoluteUri ?? "https://www.googleapis.com/drive/v3/").TrimEnd('/') + "/");

    private static Uri TokenEndpoint(ConnectorSettings settings) => settings.Address("tokenEndpoint") ?? new Uri("https://oauth2.googleapis.com/token");

    private async Task<JsonDocument> GetAsync(ConnectorConfig config, string relative, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        using var request = await RequestAsync(config, new Uri(Api(config), relative), cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, Uri address, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(config, cancellationToken).ConfigureAwait(false));
        return request;
    }

    private async Task<string> TokenAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false)
            ?? throw new AuthenticationPortException("The data source has not signed in.");
        if (config.Credential!.Method != ConnectorAuthMethod.ServiceAccount)
        {
            return OAuthTokens.AccessToken(secret);
        }

        JsonElement key;
        try
        {
            key = JsonDocument.Parse(secret).RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new AuthenticationPortException("The service account key is not a key file.");
        }

        var email = OAuthTokens.Required(key, "client_email");
        var pem = OAuthTokens.Required(key, "private_key");
        var settings = new ConnectorSettings(config.Settings);
        var endpoint = settings.Address("tokenEndpoint") ?? (key.TryGetProperty("token_uri", out var uri) && Uri.TryCreate(uri.GetString(), UriKind.Absolute, out var given) ? given : TokenEndpoint(settings));
        var subject = settings.Text("subject");
        return await _appTokens.GetAsync($"{email}|{subject}", async () =>
        {
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var claims = new Dictionary<string, object>(StringComparer.Ordinal) { ["iss"] = email, ["scope"] = ReadScope, ["aud"] = endpoint.AbsoluteUri, ["iat"] = now, ["exp"] = now + 3600 };
            if (subject is not null)
            {
                claims["sub"] = subject;
            }

            using var answer = await OAuthTokens.PostAsync(_client.Value, endpoint,
                [new("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"), new("assertion", OAuthTokens.SignRs256(claims, pem))], clock, cancellationToken).ConfigureAwait(false);
            return (answer.RootElement.GetProperty("access_token").GetString()!, answer.RootElement.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 3600);
        }, cancellationToken).ConfigureAwait(false);
    }
}

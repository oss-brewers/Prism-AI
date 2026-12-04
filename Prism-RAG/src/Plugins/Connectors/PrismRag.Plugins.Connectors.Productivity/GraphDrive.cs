using System.Collections.Concurrent;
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
/// The files of a Microsoft 365 drive through Microsoft Graph (FR-CON-010): a OneDrive, or a SharePoint site's document
/// library. A sync reads the drive's delta query: the first from the start, each later one from the delta link the last
/// gave, so that only what changed comes, deletions included; a page's next link is its checkpoint. It signs in with
/// OAuth on behalf of a user (a public client with a proof key, so no client secret), or as an application with the
/// client credentials of its registration.
/// </summary>
public abstract class GraphDriveConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector, IOAuthConnector
{
    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, "graph"));
    private readonly AppTokenCache _appTokens = new(clock);
    private readonly ConcurrentDictionary<string, string> _drives = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public abstract ConnectorDescriptor Descriptor { get; }

    /// <inheritdoc />
    public OAuthDescriptor OAuth { get; } = new(
        new Uri("https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize"),
        new Uri("https://login.microsoftonline.com/organizations/oauth2/v2.0/token"),
        ["offline_access", "User.Read", "Files.Read.All", "Sites.Read.All"]);

    /// <summary>The settings every Graph drive connector reads, besides those of its kind.</summary>
    protected const string CommonSettings = """
        "clientId":{"type":"string","maxLength":100,"description":"The application (client) id of the registration, for signing in on behalf of a user."},
        "tenant":{"type":"string","maxLength":100,"description":"The directory (tenant) id or domain; organizations when not given."},
        "folder":{"type":"string","maxLength":1000,"description":"Only the files under this folder of the drive, as /Shared/Reports."},
        "graphEndpoint":{"type":"string","maxLength":500,"description":"Microsoft Graph's address; https://graph.microsoft.com/v1.0/ when not given."},
        "loginEndpoint":{"type":"string","maxLength":500,"description":"The identity platform's address; https://login.microsoftonline.com/ when not given."},
        "scope":{"type":"object","properties":{"folder":{"type":"string","description":"A link's narrower folder."}}}
        """;

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
            await DriveAsync(config, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var drive = await DriveAsync(request.Config, cancellationToken).ConfigureAwait(false);
        var folder = Folder(new ConnectorSettings(request.Config.Settings));
        var next = request.Checkpoint is { Length: > 0 } checkpoint ? new Uri(checkpoint) : new Uri(Graph(request.Config), $"{drive}/root/delta");
        while (true)
        {
            using var page = await GetAsync(request.Config, next, cancellationToken).ConfigureAwait(false);
            var root = page.RootElement;
            var items = new List<SourceItem>();
            foreach (var item in root.GetProperty("value").EnumerateArray())
            {
                if (Map(item, folder) is { } mapped)
                {
                    items.Add(mapped);
                }
            }

            if (root.TryGetProperty("@odata.nextLink", out var nextLink))
            {
                next = new Uri(nextLink.GetString()!);
                yield return new SourceBatch(items, next.AbsoluteUri);
                continue;
            }

            yield return new SourceBatch(items, root.TryGetProperty("@odata.deltaLink", out var delta) ? delta.GetString() : null);
            yield break;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // A delta from the start lists what the drive holds now.
        await foreach (var batch in SyncAsync(new SyncRequest(request.Config), cancellationToken).ConfigureAwait(false))
        {
            foreach (var item in batch.Items.Where(item => !item.IsDeleted))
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
        var drive = await DriveAsync(config, cancellationToken).ConfigureAwait(false);
        using var request = await RequestAsync(config, new Uri(Graph(config), $"{drive}/items/{Uri.EscapeDataString(item.ExternalId)}/content"), cancellationToken).ConfigureAwait(false);
        return await ConnectorSupport.StreamAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ConnectorCredential> ExchangeAsync(OAuthCallback callback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var settings = new ConnectorSettings(callback.Config?.Settings ?? default);
        var clientId = settings.Text("clientId") ?? throw new AuthenticationPortException("The data source names no client id.");
        var credential = await OAuthTokens.ExchangeAsync(_client.Value, TokenEndpoint(settings), callback, clientId, null, clock, cancellationToken).ConfigureAwait(false);

        // The account is the user the tokens act for.
        using var me = new HttpRequestMessage(HttpMethod.Get, new Uri(Graph(settings), "me"));
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", OAuthTokens.AccessToken(credential.Secret.Value));
        using var user = JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, me, clock, cancellationToken).ConfigureAwait(false));
        return credential with { Account = user.RootElement.TryGetProperty("userPrincipalName", out var name) ? name.GetString() : null };
    }

    /// <inheritdoc />
    public Task<ConnectorCredential> RefreshAsync(ConnectorCredential credential, CancellationToken cancellationToken) =>
        OAuthTokens.RefreshAsync(_client.Value, secrets, credential, clock, cancellationToken);

    /// <summary>A drive item as a source item: its id, cTag (eTag when none) as version, path, author and type; a folder is not one.</summary>
    public static SourceItem? Map(JsonElement item, string? folder)
    {
        var id = item.GetProperty("id").GetString()!;
        if (item.TryGetProperty("deleted", out _))
        {
            return new SourceItem(new SourceItemRef(id), item.TryGetProperty("name", out var deletedName) ? deletedName.GetString() ?? id : id) { IsDeleted = true };
        }

        if (item.TryGetProperty("folder", out _) || item.TryGetProperty("root", out _) || !item.TryGetProperty("file", out var file))
        {
            return null;
        }

        var parent = item.TryGetProperty("parentReference", out var reference) && reference.TryGetProperty("path", out var path) ? path.GetString() ?? string.Empty : string.Empty;
        var colon = parent.IndexOf(':', StringComparison.Ordinal);
        var folderPath = Uri.UnescapeDataString(colon < 0 ? "/" : parent[(colon + 1)..]) is { Length: > 0 } relative ? relative : "/";
        if (folder is not null && !(folderPath + "/").StartsWith(folder.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var version = (item.TryGetProperty("cTag", out var ctag) ? ctag.GetString() : null) ?? (item.TryGetProperty("eTag", out var etag) ? etag.GetString() : null);
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (item.TryGetProperty("lastModifiedBy", out var by) && by.TryGetProperty("user", out var user) && user.TryGetProperty("displayName", out var author) && author.GetString() is { } name)
        {
            metadata["author"] = name;
        }

        if (item.TryGetProperty("createdDateTime", out var created) && created.GetString() is { } createdAt)
        {
            metadata["created_at"] = createdAt;
        }

        return new SourceItem(
            new SourceItemRef(id, version, ConnectorSupport.Date(item.TryGetProperty("lastModifiedDateTime", out var modified) ? modified.GetString() : null)),
            item.GetProperty("name").GetString() ?? id)
        {
            Length = item.TryGetProperty("size", out var size) && size.TryGetInt64(out var length) ? length : null,
            MediaType = file.TryGetProperty("mimeType", out var mime) ? mime.GetString() : null,
            Url = item.TryGetProperty("webUrl", out var web) && Uri.TryCreate(web.GetString(), UriKind.Absolute, out var url) ? url : null,
            Path = folderPath,
            Metadata = metadata,
        };
    }

    /// <summary>The drive's path in Graph, from the settings of the connector's kind.</summary>
    protected abstract Task<string> ResolveDriveAsync(ConnectorConfig config, Func<Uri, Task<JsonDocument>> get, bool asApplication, CancellationToken cancellationToken);

    /// <summary>The faults of the settings of the connector's kind.</summary>
    private protected abstract IEnumerable<ValidationIssue> CheckKind(ConnectorSettings settings);

    /// <summary>Microsoft Graph's address under the settings.</summary>
    protected static Uri Graph(ConnectorConfig config) => Graph(new ConnectorSettings(config?.Settings ?? default));

    private static Uri Graph(ConnectorSettings settings) => new((settings.Address("graphEndpoint")?.AbsoluteUri ?? "https://graph.microsoft.com/v1.0/").TrimEnd('/') + "/");

    private static Uri TokenEndpoint(ConnectorSettings settings, string? tenant = null) =>
        new(new Uri((settings.Address("loginEndpoint")?.AbsoluteUri ?? "https://login.microsoftonline.com/").TrimEnd('/') + "/"), $"{Uri.EscapeDataString(tenant ?? settings.Text("tenant") ?? "organizations")}/oauth2/v2.0/token");

    private static string? Folder(ConnectorSettings settings) =>
        (settings.Text("folder"), settings.Scoped("folder")) switch
        {
            (null, null) => null,
            (var source, null) => "/" + source!.Trim('/'),
            (null, var link) => "/" + link!.Trim('/'),
            var (source, link) => "/" + source!.Trim('/') + "/" + link!.Trim('/'),
        };

    private List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = CheckKind(settings).ToList();
        foreach (var name in new[] { "graphEndpoint", "loginEndpoint" })
        {
            if (settings.Text(name) is not null && settings.Address(name) is null)
            {
                issues.Add(new(name, "The address is an http or https address."));
            }
        }

        return issues;
    }

    private async Task<string> DriveAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var key = config.Settings.GetRawText();
        if (_drives.TryGetValue(key, out var known))
        {
            return known;
        }

        var drive = await ResolveDriveAsync(config, address => GetAsync(config, address, cancellationToken), config.Credential?.Method == ConnectorAuthMethod.ServiceAccount, cancellationToken).ConfigureAwait(false);
        _drives[key] = drive;
        return drive;
    }

    private async Task<JsonDocument> GetAsync(ConnectorConfig config, Uri address, CancellationToken cancellationToken)
    {
        using var request = await RequestAsync(config, address, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(await ConnectorSupport.TextAsync(_client.Value, request, clock, cancellationToken).ConfigureAwait(false));
    }

    private async Task<HttpRequestMessage> RequestAsync(ConnectorConfig config, Uri address, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(config, cancellationToken).ConfigureAwait(false));
        return request;
    }

    // The access token: the user's, or the application's own from its client credentials.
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
            throw new AuthenticationPortException("The application's credentials are a JSON object of tenantId, clientId and clientSecret.");
        }

        var tenant = OAuthTokens.Required(key, "tenantId");
        var clientId = OAuthTokens.Required(key, "clientId");
        var clientSecret = OAuthTokens.Required(key, "clientSecret");
        var endpoint = TokenEndpoint(new ConnectorSettings(config.Settings), tenant);
        return await _appTokens.GetAsync($"{endpoint}|{clientId}", async () =>
        {
            using var answer = await OAuthTokens.PostAsync(_client.Value, endpoint,
                [new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", clientSecret), new("scope", "https://graph.microsoft.com/.default")],
                clock, cancellationToken).ConfigureAwait(false);
            return (answer.RootElement.GetProperty("access_token").GetString()!, answer.RootElement.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 3600);
        }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A user's OneDrive (plugin <c>connector.onedrive</c>): the signed-in user's own drive, or a drive or user named.</summary>
public sealed class OneDriveConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : GraphDriveConnector(clients, secrets, clock)
{
    /// <summary>The connector's id.</summary>
    public const string Id = "onedrive";

    /// <inheritdoc />
    public override ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "OneDrive",
        AuthMethods = [ConnectorAuthMethod.OAuth, ConnectorAuthMethod.ServiceAccount],
        Capabilities = ConnectorCapabilities.IncrementalCursor | ConnectorCapabilities.DeletionDetection,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "driveId":{"type":"string","maxLength":200,"description":"The drive; the signed-in user's own when not given."},
              "userId":{"type":"string","maxLength":200,"description":"The user whose drive is read, when signing in as an application."},
            """ + CommonSettings + "}}"),
    };

    /// <inheritdoc />
    private protected override IEnumerable<ValidationIssue> CheckKind(ConnectorSettings settings) => [];

    /// <inheritdoc />
    protected override Task<string> ResolveDriveAsync(ConnectorConfig config, Func<Uri, Task<JsonDocument>> get, bool asApplication, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var settings = new ConnectorSettings(config.Settings);
        return settings.Text("driveId") is { } drive ? Task.FromResult($"drives/{Uri.EscapeDataString(drive)}")
            : settings.Text("userId") is { } user ? Task.FromResult($"users/{Uri.EscapeDataString(user)}/drive")
            : asApplication ? throw new PermanentPortException("An application reads a drive or user named: give driveId or userId.")
            : Task.FromResult("me/drive");
    }
}

/// <summary>A SharePoint site's document library (plugin <c>connector.sharepoint</c>), found by the site and the library's name.</summary>
public sealed class SharePointConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : GraphDriveConnector(clients, secrets, clock)
{
    /// <summary>The connector's id.</summary>
    public const string Id = "sharepoint";

    /// <inheritdoc />
    public override ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "SharePoint",
        AuthMethods = [ConnectorAuthMethod.OAuth, ConnectorAuthMethod.ServiceAccount],
        Capabilities = ConnectorCapabilities.IncrementalCursor | ConnectorCapabilities.DeletionDetection,
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["site"],"properties":{
              "site":{"type":"string","maxLength":500,"description":"The site, as contoso.sharepoint.com:/sites/Team, or its id."},
              "library":{"type":"string","maxLength":200,"description":"The document library's name; Documents when not given."},
            """ + CommonSettings + "}}"),
    };

    /// <inheritdoc />
    private protected override IEnumerable<ValidationIssue> CheckKind(ConnectorSettings settings)
    {
        if (settings.Text("site") is null)
        {
            yield return new("site", "Name the site, as contoso.sharepoint.com:/sites/Team.");
        }
    }

    /// <inheritdoc />
    protected override async Task<string> ResolveDriveAsync(ConnectorConfig config, Func<Uri, Task<JsonDocument>> get, bool asApplication, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(get);
        cancellationToken.ThrowIfCancellationRequested();
        var settings = new ConnectorSettings(config.Settings);
        var site = settings.Text("site")!;
        string siteId;
        using (var found = await get(new Uri(Graph(config), "sites/" + string.Join('/', site.Split('/').Select(part => Uri.EscapeDataString(part).Replace("%3A", ":", StringComparison.Ordinal))))).ConfigureAwait(false))
        {
            siteId = found.RootElement.GetProperty("id").GetString()!;
        }

        var library = settings.Text("library") ?? "Documents";
        using var drives = await get(new Uri(Graph(config), $"sites/{Uri.EscapeDataString(siteId)}/drives")).ConfigureAwait(false);
        var drive = drives.RootElement.GetProperty("value").EnumerateArray().FirstOrDefault(candidate => string.Equals(candidate.GetProperty("name").GetString(), library, StringComparison.OrdinalIgnoreCase));
        return drive.ValueKind == JsonValueKind.Object
            ? $"drives/{Uri.EscapeDataString(drive.GetProperty("id").GetString()!)}"
            : throw new PermanentPortException($"The site has no document library named {library}.");
    }
}

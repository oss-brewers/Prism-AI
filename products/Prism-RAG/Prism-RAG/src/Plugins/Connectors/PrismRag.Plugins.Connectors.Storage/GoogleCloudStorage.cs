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

namespace PrismRag.Plugins.Connectors.Storage;

/// <summary>
/// A Google Cloud Storage bucket (FR-CON-010; plugin <c>connector.gcs</c>): its objects, or those under a prefix, read
/// through the JSON API. It signs in with a service account's key, from which it makes a signed assertion (RS256) and
/// exchanges it for an access token, kept until shortly before it expires; a public bucket needs no key. An object's
/// generation is its version; a sync lists the bucket in name order and resumes after the last name it gave.
/// </summary>
public sealed class GoogleCloudStorageConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    // One guarded client for the connector's calls; the host's factory owns its handler.
    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <summary>The connector's id.</summary>
    public const string Id = "gcs";

    /// <summary>The scope the access token is asked for.</summary>
    public const string ReadScope = "https://www.googleapis.com/auth/devstorage.read_only";

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Google Cloud Storage",
        AuthMethods = [ConnectorAuthMethod.ServiceAccount, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["bucket"],"properties":{
              "bucket":{"type":"string","minLength":3,"maxLength":222,"description":"The bucket."},
              "endpoint":{"type":"string","maxLength":500,"description":"The JSON API's address; https://storage.googleapis.com when not given."},
              "prefix":{"type":"string","maxLength":1000,"description":"Only the objects whose names start with it."},
              "scope":{"type":"object","properties":{"prefix":{"type":"string","description":"A link's narrower prefix."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        return await ConnectorSupport.ValidateAsync(Check(new ConnectorSettings(config.Settings)), async () =>
        {
            var target = await TargetAsync(config, cancellationToken).ConfigureAwait(false);
            await foreach (var _ in ListAsync(target, null, 1, cancellationToken).ConfigureAwait(false))
            {
                break;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceBatch> SyncAsync(SyncRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in ConnectorSupport.BatchesAsync(ListAsync(target, request.Checkpoint, 1000, cancellationToken), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var item in ListAsync(target, null, 1000, cancellationToken).ConfigureAwait(false))
        {
            yield return item.Reference;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> FetchAsync(ConnectorConfig config, SourceItemRef item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(item);
        var target = await TargetAsync(config, cancellationToken).ConfigureAwait(false);
        using var request = await RequestAsync(target, $"storage/v1/b/{Uri.EscapeDataString(target.Bucket)}/o/{Uri.EscapeDataString(item.ExternalId)}?alt=media", cancellationToken).ConfigureAwait(false);
        return await ConnectorSupport.StreamAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The signed assertion of a service account (RS256), which its token endpoint exchanges for an access token.</summary>
    public static string Assertion(string clientEmail, string privateKeyPem, Uri tokenUri, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(tokenUri);
        static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = Encode(Encoding.UTF8.GetBytes("""{"alg":"RS256","typ":"JWT"}"""));
        var issued = now.ToUnixTimeSeconds();
        var claims = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["iss"] = clientEmail,
            ["scope"] = ReadScope,
            ["aud"] = tokenUri.AbsoluteUri,
            ["iat"] = issued,
            ["exp"] = issued + 3600,
        }));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Encode(signature)}";
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        if (settings.Text("bucket") is null)
        {
            issues.Add(new("bucket", "Name the bucket."));
        }

        if (settings.Text("endpoint") is not null && settings.Address("endpoint") is null)
        {
            issues.Add(new("endpoint", "The endpoint is an http or https address."));
        }

        return issues;
    }

    private async Task<GcsTarget> TargetAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var endpoint = settings.Address("endpoint") ?? new Uri("https://storage.googleapis.com/");
        var key = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);
        var prefix = (settings.Text("prefix") ?? string.Empty) + (settings.Scoped("prefix") ?? string.Empty);
        return new GcsTarget(_client.Value, new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/"), settings.Text("bucket")!, prefix, key);
    }

    private async IAsyncEnumerable<SourceItem> ListAsync(GcsTarget target, string? after, int pageSize, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? page = null;
        do
        {
            var query = $"storage/v1/b/{Uri.EscapeDataString(target.Bucket)}/o?maxResults={pageSize.ToString(CultureInfo.InvariantCulture)}";
            if (target.Prefix.Length > 0)
            {
                query += "&prefix=" + Uri.EscapeDataString(target.Prefix);
            }

            if (page is not null)
            {
                query += "&pageToken=" + Uri.EscapeDataString(page);
            }
            else if (after is not null)
            {
                query += "&startOffset=" + Uri.EscapeDataString(after);
            }

            using var request = await RequestAsync(target, query, cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(await ConnectorSupport.TextAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false));
            var root = document.RootElement;
            if (root.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString()!;
                    if (name.EndsWith('/', StringComparison.Ordinal))
                    {
                        continue;
                    }

                    yield return new SourceItem(
                        new SourceItemRef(name, item.TryGetProperty("generation", out var generation) ? generation.GetString() : null, ConnectorSupport.Date(item.TryGetProperty("updated", out var updated) ? updated.GetString() : null)),
                        ConnectorSupport.NameOf(name))
                    {
                        Length = item.TryGetProperty("size", out var size) && long.TryParse(size.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ? length : null,
                        MediaType = item.TryGetProperty("contentType", out var type) && type.GetString() is { Length: > 0 } media && media != "application/octet-stream" ? media : null,
                        Path = ConnectorSupport.FolderOf(name),
                        Url = new Uri($"https://storage.cloud.google.com/{Uri.EscapeDataString(target.Bucket)}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}"),
                    };
                }
            }

            page = root.TryGetProperty("nextPageToken", out var next) && next.GetString() is { Length: > 0 } token ? token : null;
        }
        while (page is not null);
    }

    private async Task<HttpRequestMessage> RequestAsync(GcsTarget target, string relative, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(target.Endpoint, relative));
        if (target.Key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(target, cancellationToken).ConfigureAwait(false));
        }

        return request;
    }

    // An access token of the service account, made again shortly before it expires.
    private async Task<string> TokenAsync(GcsTarget target, CancellationToken cancellationToken)
    {
        string email;
        string pem;
        Uri tokenUri;
        try
        {
            using var key = JsonDocument.Parse(target.Key!);
            email = key.RootElement.GetProperty("client_email").GetString()!;
            pem = key.RootElement.GetProperty("private_key").GetString()!;
            tokenUri = new Uri(key.RootElement.TryGetProperty("token_uri", out var uri) ? uri.GetString()! : "https://oauth2.googleapis.com/token");
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException)
        {
            throw new AuthenticationPortException("The service account key is not a key file: it needs client_email and private_key.");
        }

        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(email, out var kept) && kept.Expires - TimeSpan.FromMinutes(5) > now)
        {
            return kept.Token;
        }

        string assertion;
        try
        {
            assertion = Assertion(email, pem, tokenUri, now);
        }
        catch (Exception failure) when (failure is CryptographicException or ArgumentException)
        {
            throw new AuthenticationPortException($"The service account's private key could not be read: {failure.Message}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, tokenUri)
        {
            Content = new FormUrlEncodedContent([new("grant_type", "urn:ietf:params:oauth:grant-type:jwt-bearer"), new("assertion", assertion)]),
        };
        using var document = JsonDocument.Parse(await ConnectorSupport.TextAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false));
        var token = document.RootElement.GetProperty("access_token").GetString()!;
        var lifetime = document.RootElement.TryGetProperty("expires_in", out var expires) && expires.TryGetInt32(out var seconds) ? seconds : 3600;
        _tokens[email] = (token, now.AddSeconds(lifetime));
        return token;
    }

    private sealed record GcsTarget(HttpClient Client, Uri Endpoint, string Bucket, string Prefix, string? Key);
}

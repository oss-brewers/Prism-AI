using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Storage;

/// <summary>
/// An S3-compatible object store (FR-CON-010; plugin <c>connector.s3</c>): a bucket, or the objects under a prefix of it,
/// read with <c>ListObjectsV2</c> and <c>GetObject</c>, signed with Signature Version 4. It covers Amazon S3 and every
/// store that speaks its API at an endpoint of its own (with path-style addresses). An object's ETag is its version, so an
/// unchanged object is not fetched again; a sync lists the bucket in key order and resumes after the last key it gave.
/// </summary>
public sealed class S3CompatibleConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    // One guarded client for the connector's calls; the host's factory owns its handler.
    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <summary>The connector's id.</summary>
    public const string Id = "s3";

    private static readonly XNamespace _s3 = "http://s3.amazonaws.com/doc/2006-03-01/";

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "S3-compatible object storage",
        AuthMethods = [ConnectorAuthMethod.Basic, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["bucket"],"properties":{
              "bucket":{"type":"string","minLength":3,"maxLength":63,"description":"The bucket."},
              "region":{"type":"string","maxLength":40,"description":"The region; us-east-1 when not given."},
              "endpoint":{"type":"string","maxLength":500,"description":"The store's address, for a store other than Amazon S3; addresses are path-style."},
              "prefix":{"type":"string","maxLength":1000,"description":"Only the objects whose keys start with it."},
              "scope":{"type":"object","properties":{"prefix":{"type":"string","description":"A link's narrower prefix."}}}}}
            """),
    };

    /// <inheritdoc />
    public async Task<ValidationOutcome> ValidateAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(config);
        var issues = Check(new ConnectorSettings(config.Settings));
        return await ConnectorSupport.ValidateAsync(issues, async () =>
        {
            var target = await TargetAsync(config, cancellationToken).ConfigureAwait(false);
            await foreach (var _ in PageAsync(target, null, 1, cancellationToken).ConfigureAwait(false))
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
        await foreach (var batch in ConnectorSupport.BatchesAsync(ListAsync(target, request.Checkpoint, cancellationToken), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var item in ListAsync(target, null, cancellationToken).ConfigureAwait(false))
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
        using var request = target.Request(target.ObjectAddress(item.ExternalId), clock.GetUtcNow());
        return await ConnectorSupport.StreamAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false);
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

    private async Task<S3Target> TargetAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new Abstractions.Errors.PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var region = settings.Text("region") ?? "us-east-1";
        var bucket = settings.Text("bucket")!;
        var endpoint = settings.Address("endpoint");
        var keys = ConnectorSupport.Basic(await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false));
        var prefix = (settings.Text("prefix") ?? string.Empty) + (settings.Scoped("prefix") ?? string.Empty);
        var baseAddress = endpoint is null
            ? new Uri($"https://{bucket}.s3.{region}.amazonaws.com/")
            : new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/" + Uri.EscapeDataString(bucket) + "/");
        return new S3Target(_client.Value, baseAddress, region, prefix, keys);
    }

    // Every object of the target from after a key, in key order, page by page.
    private async IAsyncEnumerable<SourceItem> ListAsync(S3Target target, string? after, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in PageAsync(target, after, 1000, cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    private async IAsyncEnumerable<SourceItem> PageAsync(S3Target target, string? after, int pageSize, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? continuation = null;
        do
        {
            var query = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["list-type"] = "2", ["max-keys"] = pageSize.ToString(CultureInfo.InvariantCulture) };
            if (target.Prefix.Length > 0)
            {
                query["prefix"] = target.Prefix;
            }

            if (continuation is not null)
            {
                query["continuation-token"] = continuation;
            }
            else if (after is not null)
            {
                query["start-after"] = after;
            }

            using var request = target.Request(new Uri(target.BaseAddress, "?" + S3Signer.Query(query)), clock.GetUtcNow());
            var document = XDocument.Parse(await ConnectorSupport.TextAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false));
            var root = document.Root!;
            var ns = root.Name.Namespace == XNamespace.None ? XNamespace.None : _s3;
            foreach (var content in root.Elements(ns + "Contents"))
            {
                var key = content.Element(ns + "Key")?.Value;
                if (key is null || key.EndsWith('/', StringComparison.Ordinal))
                {
                    continue;
                }

                yield return new SourceItem(
                    new SourceItemRef(key, content.Element(ns + "ETag")?.Value.Trim('"'), ConnectorSupport.Date(content.Element(ns + "LastModified")?.Value)),
                    ConnectorSupport.NameOf(key))
                {
                    Length = long.TryParse(content.Element(ns + "Size")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                    Path = ConnectorSupport.FolderOf(key),
                    Url = target.ObjectAddress(key),
                };
            }

            continuation = string.Equals(root.Element(ns + "IsTruncated")?.Value, "true", StringComparison.OrdinalIgnoreCase) ? root.Element(ns + "NextContinuationToken")?.Value : null;
        }
        while (continuation is not null);
    }

    private sealed record S3Target(HttpClient Client, Uri BaseAddress, string Region, string Prefix, (string User, string Password)? Keys)
    {
        public Uri ObjectAddress(string key) => new(BaseAddress, string.Join('/', key.Split('/').Select(S3Signer.Encode)));

        public HttpRequestMessage Request(Uri address, DateTimeOffset now)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (Keys is { } keys)
            {
                S3Signer.Sign(request, keys.User, keys.Password, Region, "s3", now);
            }

            return request;
        }
    }
}

/// <summary>Signature Version 4 of a request without a body (AWS4-HMAC-SHA256).</summary>
public static class S3Signer
{
    /// <summary>The hash of an empty body.</summary>
    public const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    /// <summary>Signs a request: adds <c>x-amz-date</c>, <c>x-amz-content-sha256</c> and <c>Authorization</c>.</summary>
    public static void Sign(HttpRequestMessage request, string accessKeyId, string secretAccessKey, string region, string service, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.RequestUri);
        var amzDate = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = amzDate[..8];
        var uri = request.RequestUri;
        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", EmptyPayloadHash);
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host,
            ["x-amz-content-sha256"] = EmptyPayloadHash,
            ["x-amz-date"] = amzDate,
        };
        foreach (var header in request.Headers.Where(header => header.Key.Equals("range", StringComparison.OrdinalIgnoreCase)))
        {
            headers["range"] = string.Join(',', header.Value);
        }

        var signedHeaders = string.Join(';', headers.Keys);
        var canonical = string.Join('\n',
            request.Method.Method,
            uri.AbsolutePath.Length == 0 ? "/" : uri.AbsolutePath,
            CanonicalQuery(uri.Query),
            string.Concat(headers.Select(header => $"{header.Key}:{header.Value.Trim()}\n")),
            signedHeaders,
            EmptyPayloadHash);
        var scope = $"{date}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secretAccessKey), date), region), service), "aws4_request");
        var signature = Hex(Hmac(key, toSign));
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={accessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
    }

    /// <summary>A query of names and values encoded as the signature encodes them, sorted by name.</summary>
    public static string Query(IEnumerable<KeyValuePair<string, string>> parameters) =>
        string.Join('&', parameters.OrderBy(parameter => parameter.Key, StringComparer.Ordinal).Select(parameter => $"{Encode(parameter.Key)}={Encode(parameter.Value)}"));

    /// <summary>RFC 3986 percent-encoding of everything but the unreserved characters.</summary>
    public static string Encode(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    // The query as the address carries it, decoded and encoded again, sorted by name.
    private static string CanonicalQuery(string query)
    {
        if (query.Length <= 1)
        {
            return string.Empty;
        }

        return Query(query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair =>
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            return equals < 0
                ? new KeyValuePair<string, string>(Uri.UnescapeDataString(pair), string.Empty)
                : new KeyValuePair<string, string>(Uri.UnescapeDataString(pair[..equals]), Uri.UnescapeDataString(pair[(equals + 1)..]));
        }));
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}

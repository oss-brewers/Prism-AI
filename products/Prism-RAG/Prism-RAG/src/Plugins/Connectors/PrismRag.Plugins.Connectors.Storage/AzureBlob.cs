using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Connectors.Storage;

/// <summary>
/// An Azure Blob Storage container (FR-CON-010; plugin <c>connector.azure-blob</c>): its blobs, or those under a prefix,
/// read with <c>List Blobs</c> and <c>Get Blob</c>. It signs in with the account's key (Shared Key) or a shared access
/// signature; a public container needs neither. A blob's ETag is its version; a sync lists the container in name order
/// and resumes after the last name it gave.
/// </summary>
public sealed class AzureBlobConnector(IGuardedHttpClientFactory clients, ISecretStore secrets, TimeProvider clock) : IDataSourceConnector
{
    // One guarded client for the connector's calls; the host's factory owns its handler.
    private readonly Lazy<HttpClient> _client = new(() => ConnectorHttp.CreateClient(clients, Id));

    /// <summary>The connector's id.</summary>
    public const string Id = "azure-blob";

    /// <summary>The version of the service's REST API the requests ask for.</summary>
    public const string ServiceVersion = "2021-08-06";

    /// <inheritdoc />
    public ConnectorDescriptor Descriptor { get; } = new()
    {
        Id = Id,
        DisplayName = "Azure Blob Storage",
        AuthMethods = [ConnectorAuthMethod.ApiKey, ConnectorAuthMethod.None],
        ConfigSchema = JsonSchemaDocument.Parse("""
            {"type":"object","required":["account","container"],"properties":{
              "account":{"type":"string","minLength":3,"maxLength":24,"description":"The storage account's name."},
              "container":{"type":"string","minLength":3,"maxLength":63,"description":"The container."},
              "endpoint":{"type":"string","maxLength":500,"description":"The blob service's address; https://{account}.blob.core.windows.net when not given."},
              "prefix":{"type":"string","maxLength":1000,"description":"Only the blobs whose names start with it."},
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
            await foreach (var _ in ListAsync(target, 1, cancellationToken).ConfigureAwait(false))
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
        await foreach (var batch in ConnectorSupport.BatchesAsync(ListAsync(target, 5000, cancellationToken), request.Checkpoint, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<SourceItemRef> EnumerateAsync(SnapshotRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = await TargetAsync(request.Config, cancellationToken).ConfigureAwait(false);
        await foreach (var item in ListAsync(target, 5000, cancellationToken).ConfigureAwait(false))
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
        using var request = target.Request(target.BlobPath(item.ExternalId), new Dictionary<string, string>(), clock.GetUtcNow());
        return await ConnectorSupport.StreamAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The Shared Key signature of a request without a body: the method, eleven standard headers (all empty but
    /// <c>Range</c>), the <c>x-ms-</c> headers and the canonical resource, signed with HMAC-SHA256 under the account key.
    /// The header and parameter names are given in lower case, as the signature has them.
    /// </summary>
    public static string SharedKey(string account, string key, string method, string path, IReadOnlyDictionary<string, string> query, IReadOnlyDictionary<string, string> msHeaders)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(msHeaders);
        var headers = string.Concat(msHeaders.OrderBy(header => header.Key, StringComparer.Ordinal).Select(header => $"{header.Key}:{header.Value.Trim()}\n"));
        var resource = new StringBuilder($"/{account}{path}");
        foreach (var parameter in query.OrderBy(parameter => parameter.Key, StringComparer.Ordinal))
        {
            resource.Append('\n').Append(parameter.Key).Append(':').Append(parameter.Value);
        }

        var toSign = $"{method}\n\n\n\n\n\n\n\n\n\n\n\n{headers}{resource}";
        var signature = Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(key), Encoding.UTF8.GetBytes(toSign)));
        return $"SharedKey {account}:{signature}";
    }

    private static List<ValidationIssue> Check(ConnectorSettings settings)
    {
        var issues = new List<ValidationIssue>();
        if (settings.Text("account") is null)
        {
            issues.Add(new("account", "Name the storage account."));
        }

        if (settings.Text("container") is null)
        {
            issues.Add(new("container", "Name the container."));
        }

        if (settings.Text("endpoint") is not null && settings.Address("endpoint") is null)
        {
            issues.Add(new("endpoint", "The endpoint is an http or https address."));
        }

        return issues;
    }

    private async Task<AzureTarget> TargetAsync(ConnectorConfig config, CancellationToken cancellationToken)
    {
        var settings = new ConnectorSettings(config.Settings);
        if (Check(settings) is { Count: > 0 } issues)
        {
            throw new PermanentPortException($"The settings are not valid: {issues[0].Field}: {issues[0].Message}");
        }

        var account = settings.Text("account")!;
        var endpoint = settings.Address("endpoint") ?? new Uri($"https://{account}.blob.core.windows.net/");
        var secret = await ConnectorSupport.SecretAsync(config, secrets, cancellationToken).ConfigureAwait(false);

        // A shared access signature is a query of its own; anything else is the account key.
        string? sas = null;
        string? key = null;
        if (secret is { Length: > 0 })
        {
            if (secret.Contains("sig=", StringComparison.Ordinal))
            {
                sas = secret.TrimStart('?');
            }
            else
            {
                key = secret;
            }
        }

        var prefix = (settings.Text("prefix") ?? string.Empty) + (settings.Scoped("prefix") ?? string.Empty);
        return new AzureTarget(_client.Value, endpoint, account, settings.Text("container")!, prefix, key, sas);
    }

    private async IAsyncEnumerable<SourceItem> ListAsync(AzureTarget target, int pageSize, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? marker = null;
        do
        {
            var query = new Dictionary<string, string>(StringComparer.Ordinal) { ["restype"] = "container", ["comp"] = "list", ["maxresults"] = pageSize.ToString(CultureInfo.InvariantCulture) };
            if (target.Prefix.Length > 0)
            {
                query["prefix"] = target.Prefix;
            }

            if (marker is not null)
            {
                query["marker"] = marker;
            }

            using var request = target.Request($"/{target.Container}", query, clock.GetUtcNow());
            var root = XDocument.Parse(await ConnectorSupport.TextAsync(target.Client, request, clock, cancellationToken).ConfigureAwait(false)).Root!;
            foreach (var blob in root.Element("Blobs")?.Elements("Blob") ?? [])
            {
                var name = blob.Element("Name")?.Value;
                var properties = blob.Element("Properties");
                if (name is null || properties is null)
                {
                    continue;
                }

                yield return new SourceItem(
                    new SourceItemRef(name, properties.Element("Etag")?.Value.Trim('"'), ConnectorSupport.Date(properties.Element("Last-Modified")?.Value)),
                    ConnectorSupport.NameOf(name))
                {
                    Length = long.TryParse(properties.Element("Content-Length")?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                    MediaType = properties.Element("Content-Type")?.Value is { Length: > 0 } type && type != "application/octet-stream" ? type : null,
                    Path = ConnectorSupport.FolderOf(name),
                    Url = new Uri(target.Endpoint, target.BlobPath(name).TrimStart('/')),
                };
            }

            marker = root.Element("NextMarker")?.Value is { Length: > 0 } next ? next : null;
        }
        while (marker is not null);
    }

    private sealed record AzureTarget(HttpClient Client, Uri Endpoint, string Account, string Container, string Prefix, string? Key, string? Sas)
    {
        public string BlobPath(string name) => $"/{Container}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}";

        public HttpRequestMessage Request(string path, IReadOnlyDictionary<string, string> query, DateTimeOffset now)
        {
            var parameters = string.Join('&', query.Select(parameter => $"{parameter.Key}={Uri.EscapeDataString(parameter.Value)}"));
            if (Sas is not null)
            {
                parameters = parameters.Length == 0 ? Sas : $"{parameters}&{Sas}";
            }

            var basePath = Endpoint.AbsolutePath.TrimEnd('/');
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Endpoint, basePath + path + (parameters.Length == 0 ? string.Empty : "?" + parameters)));
            var msHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["x-ms-date"] = now.UtcDateTime.ToString("R", CultureInfo.InvariantCulture),
                ["x-ms-version"] = ServiceVersion,
            };
            foreach (var (name, value) in msHeaders)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            if (Key is not null)
            {
                // The signed resource is the encoded path as sent; an emulator's account in the path is named again after it.
                request.Headers.TryAddWithoutValidation("Authorization", SharedKey(Account, Key, "GET", request.RequestUri!.AbsolutePath, query, msHeaders));
            }

            return request;
        }
    }
}

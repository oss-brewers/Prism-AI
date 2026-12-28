using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Prism.Studio.Artefacts;
using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Planes.Http;

/// <summary>The settings of the HTTP reader of published artefacts, under <c>Prism:Studio:Artefacts</c> (L11, section 1).</summary>
public sealed class HttpArtefactReaderOptions
{
    /// <summary>The audience of the design part's runtime routes.</summary>
    public const string Audience = "prism-studio";

    /// <summary>The design part's address.</summary>
    public Uri? DesignPart { get; set; }

    /// <summary>The subject this runtime host calls as, which the design part's <c>Prism:Studio:Artefacts:RuntimeHosts</c> must list.</summary>
    public string Subject { get; set; } = "runtime";

    /// <summary>How long a read may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>Reads published artefacts from the design part's runtime routes (L09, section 7), for a runtime host that is not given access to
/// Studio's schema. Each call carries a service token of this host's subject for the workspace it reads, with the audience <c>prism-studio</c>. A
/// read the design part cannot answer is <see cref="ArtefactStoreUnavailableException"/>, never a null, so that the component tries later; it sits
/// behind the runtime's cache, which reads each published version once in the process's life (STU-PERF-6), so that a version read once keeps
/// building while the design part is down.</summary>
public sealed class HttpPublishedArtifactReader(HttpArtefactReaderOptions options, HttpPlaneHandler http, IServiceTokenSource tokens) : IPublishedArtifactReader, IDisposable
{
    private readonly HttpClient _client = new(http.Handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>The number of requests made, for a test of the cache.</summary>
    public long Requests => Interlocked.Read(ref _requests);

    private long _requests;

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindAsync(WorkspaceId workspace, ArtefactRef reference, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return ReadAsync(workspace, reference.Kind, reference.Name,
            $"artefacts/{Wire.Seg(workspace.Value)}/{Kind(reference.Kind)}/{Wire.Seg(reference.Name)}/{Wire.Seg(reference.Version)}", ct);
    }

    /// <inheritdoc />
    public ValueTask<PublishedArtefact?> FindOnlyVersionAsync(WorkspaceId workspace, string pinnedName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pinnedName);
        return ReadAsync(workspace, ArtefactKind.Agent, pinnedName, $"artefacts/{Wire.Seg(workspace.Value)}/agent/{Wire.Seg(pinnedName)}", ct);
    }

    /// <inheritdoc />
    public async ValueTask<Stream?> OpenBlobAsync(WorkspaceId workspace, string hash, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        using var response = await SendAsync(workspace, $"blobs/{Wire.Seg(workspace.Value)}/{Wire.Seg(hash)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);

        // The caller checks the hash (L09, section 7); a blob that does not match is not handed on.
        return string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase) || !IsSha256(hash)
            ? new MemoryStream(bytes, writable: false)
            : throw new ArtefactStoreUnavailableException($"The design part answered a blob whose hash is not {hash}.");
    }

    private async ValueTask<PublishedArtefact?> ReadAsync(WorkspaceId workspace, ArtefactKind kind, string name, string path, CancellationToken ct)
    {
        using var response = await SendAsync(workspace, path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var content = await response.Content.ReadAsByteArrayAsync(ct);
        var hash = Header(response, "X-Content-Hash") ?? Convert.ToHexStringLower(SHA256.HashData(content));
        if (Convert.ToHexStringLower(SHA256.HashData(content)) != hash)
        {
            throw new ArtefactStoreUnavailableException($"The design part answered the artefact {name} with content whose hash is not {hash}.");
        }

        var version = Header(response, "X-Artefact-Version") ?? path[(path.LastIndexOf('/') + 1)..];
        return new PublishedArtefact(workspace, new ArtefactRef(kind, name, Uri.UnescapeDataString(version)))
        {
            Schema = Header(response, "X-Schema") ?? string.Empty,
            Content = content,
            ContentHash = hash,
            DesignVersion = Header(response, "X-Design-Version") is { } design && Guid.TryParse(design, out var id) ? new DesignVersionId(id) : null,
            ExpiresAt = Header(response, "X-Expires-At") is { } expires
                        && DateTimeOffset.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null,
        };
    }

    private async Task<HttpResponseMessage> SendAsync(WorkspaceId workspace, string path, CancellationToken ct)
    {
        var designPart = options.DesignPart ?? throw new InvalidOperationException("The HTTP artefact reader has no design part's address: set Prism:Studio:Artefacts:DesignPart.");
        var root = designPart.ToString().EndsWith('/') ? designPart : new Uri(designPart + "/");
        var principal = new Principal(workspace, options.Subject, PrincipalKind.Service);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(options.Timeout);
        Interlocked.Increment(ref _requests);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "api/v1/runtime/" + path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.MintAsync(principal, HttpArtefactReaderOptions.Audience, ct));
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            {
                return response;
            }

            var status = (int)response.StatusCode;
            response.Dispose();
            throw new ArtefactStoreUnavailableException($"The design part answered {status} to a read of a published artefact.");
        }
        catch (HttpRequestException exception)
        {
            throw new ArtefactStoreUnavailableException("The design part could not be reached for a published artefact.", exception);
        }
        catch (OperationCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new ArtefactStoreUnavailableException("The design part did not answer a read of a published artefact in time.", exception);
        }
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() : null;

    private static bool IsSha256(string hash) => hash.Length == 64 && hash.All(Uri.IsHexDigit);

    private static string Kind(ArtefactKind kind) => kind == ArtefactKind.Agent ? "agent" : "workflow";
}

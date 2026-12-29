using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Planes.Http;

/// <summary>The settings of a run's identity and passages read from the apps part, under <c>Prism:Studio:Artefacts</c> (L11, section 1), for a
/// runtime host that reads its artefacts over HTTP.</summary>
public sealed class HttpRunReaderOptions
{
    /// <summary>The audience of the apps part's runtime routes: the same as the design part's.</summary>
    public const string Audience = HttpArtefactReaderOptions.Audience;

    /// <summary>The apps part's address.</summary>
    public Uri? AppsPart { get; set; }

    /// <summary>The subject this runtime host calls as, which the apps part's <c>Prism:Studio:Artefacts:RuntimeHosts</c> must list.</summary>
    public string Subject { get; set; } = "runtime";

    /// <summary>How long one try of a call may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How many times a call that failed in a way a retry can mend is tried again. Every call may be repeated: a read, or passages whose
    /// numbers keep what was recorded first.</summary>
    public int Retries { get; set; } = 2;

    /// <summary>The first wait before a call is tried again; it doubles.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long a run's identity, once answered, is kept in the process before it is asked again: a turn retrieves and reads memory
    /// several times as the same run. Zero keeps none.</summary>
    public TimeSpan IdentityCacheFor { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>A run's identity read from the apps part's runtime routes (L09, section 7; T10.5), for a runtime host that is not given access to
/// Studio's schema: the person who started the run with their groups, or the app with its scope, or the parent's for a child run, as the apps part's
/// <c>RunIdentities</c> finds it. Each call carries a service token of this host's subject for the run's workspace, with the audience
/// <c>prism-studio</c>. A run with no identity is null; an apps part that cannot answer is <see cref="PlaneException"/> with
/// <c>studio.plane.unavailable</c>, never a null, so that a retrieval never runs as no one by mistake.</summary>
public sealed class HttpRunIdentities(HttpRunReaderOptions options, HttpPlaneHandler http, IServiceTokenSource tokens, TimeProvider time) : IRunIdentities, IDisposable
{
    private const int MostKept = 10_000;
    private readonly AppsPartClient _client = new(options, http, tokens, time);
    private readonly ConcurrentDictionary<(string Workspace, string Run), (RunIdentity Identity, DateTimeOffset Until)> _kept = new();

    /// <summary>The number of requests made, for a test of the cache.</summary>
    public long Requests => _client.Requests;

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();

    /// <inheritdoc />
    public async ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        var key = (workspace.Value, run.Value);
        var now = time.GetUtcNow();
        if (_kept.TryGetValue(key, out var kept) && kept.Until > now)
        {
            return kept.Identity;
        }

        using var response = await _client.SendAsync(workspace, () => new HttpRequestMessage(HttpMethod.Get, Path(workspace, run, "identity")), "a run's identity", ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return null;
        }

        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(ct));
        var identity = Read(workspace, body) ?? throw AppsPartClient.Unavailable("it answered a run's identity that cannot be read");
        if (options.IdentityCacheFor > TimeSpan.Zero)
        {
            if (_kept.Count >= MostKept)
            {
                _kept.Clear();
            }

            _kept[key] = (identity, now + options.IdentityCacheFor);
        }

        return identity;
    }

    internal static string Path(WorkspaceId workspace, RunId run, string what) => $"runs/{Wire.Seg(workspace.Value)}/{Wire.Seg(run.Value)}/{what}";

    // { "principal": { "subject", "kind", "groups", "permissions" }, "datasets" }: the workspace is the path's, never the body's.
    private static RunIdentity? Read(WorkspaceId workspace, JsonElement body)
    {
        var principal = body.Prop("principal");
        if (principal.Str("subject") is not { Length: > 0 } subject || !Enum.TryParse<PrincipalKind>(principal.Str("kind"), ignoreCase: true, out var kind))
        {
            return null;
        }

        return new RunIdentity(new Principal(workspace, subject, kind) { Groups = principal.Strings("groups") ?? [] }.WithPermissions(principal.Strings("permissions") ?? []))
        {
            Datasets = body.Strings("datasets"),
        };
    }
}

/// <summary>The passages a run retrieved, written to and read from the apps part's runtime routes (L09, section 7; T10.5), for a runtime host that
/// is not given access to Studio's schema: the apps part keeps them in <c>run_passages</c>, where the end of its turn reads them to have Prism-RAG
/// attribute the answer. Each call carries a service token of this host's subject for the run's workspace, with the audience <c>prism-studio</c>; an
/// apps part that cannot answer is <see cref="PlaneException"/> with <c>studio.plane.unavailable</c>.</summary>
public sealed class HttpRunPassages(HttpRunReaderOptions options, HttpPlaneHandler http, IServiceTokenSource tokens, TimeProvider time) : IRunPassages, IDisposable
{
    private readonly AppsPartClient _client = new(options, http, tokens, time);

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();

    /// <inheritdoc />
    public async ValueTask AddAsync(WorkspaceId workspace, RunId run, IReadOnlyList<RunPassage> passages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(passages);
        if (passages.Count == 0)
        {
            return;
        }

        var body = new
        {
            passages = passages.Select(p => new { number = p.Number, binding = p.Binding, chunk = p.Chunk, @ref = p.Ref }).ToArray(),
        };
        using var response = await _client.SendAsync(workspace, () => new HttpRequestMessage(HttpMethod.Post, HttpRunIdentities.Path(workspace, run, "passages"))
        {
            Content = JsonContent.Create(body, options: Wire.Web),
        }, "a run's passages", ct);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<RunPassage>> ListAsync(WorkspaceId workspace, RunId run, CancellationToken ct)
    {
        using var response = await _client.SendAsync(workspace, () => new HttpRequestMessage(HttpMethod.Get, HttpRunIdentities.Path(workspace, run, "passages")), "a run's passages", ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return [];
        }

        var body = JsonElement.Parse(await response.Content.ReadAsStringAsync(ct));
        var passages = new List<RunPassage>();
        foreach (var item in body.Items("passages"))
        {
            if (item.Long("number") is not { } number || item.Str("binding") is not { } binding || item.Str("chunk") is not { } chunk)
            {
                throw AppsPartClient.Unavailable("it answered a run's passage that cannot be read");
            }

            passages.Add(new RunPassage((int)number, binding, chunk) { Ref = item.Str("ref") });
        }

        return [.. passages.OrderBy(p => p.Number)];
    }
}

/// <summary>The one way the runtime reaches the apps part's runtime routes: its address, a service token of this host's subject for the workspace,
/// the time limit of a try, and the tries of a call that failed in a way a retry can mend. A success or 204 is answered; anything else is
/// <c>studio.plane.unavailable</c>, a 404 included, since every route answers a run it does not know without one: a 404 means the address is not an
/// apps part's.</summary>
internal sealed class AppsPartClient(HttpRunReaderOptions options, HttpPlaneHandler http, IServiceTokenSource tokens, TimeProvider time) : IDisposable
{
    private readonly HttpClient _client = new(http.Handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private long _requests;

    public long Requests => Interlocked.Read(ref _requests);

    public void Dispose() => _client.Dispose();

    public async Task<HttpResponseMessage> SendAsync(WorkspaceId workspace, Func<HttpRequestMessage> make, string what, CancellationToken ct)
    {
        var appsPart = options.AppsPart ?? throw new InvalidOperationException("The HTTP reader of runs has no apps part's address: set Prism:Studio:Artefacts:AppsPart.");
        var root = appsPart.ToString().EndsWith('/') ? appsPart : new Uri(appsPart + "/");
        var principal = new Principal(workspace, options.Subject, PrincipalKind.Service);
        var tries = 1 + Math.Max(0, options.Retries);
        for (var attempt = 1; ; attempt++)
        {
            string failure;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(options.Timeout);
                Interlocked.Increment(ref _requests);
                try
                {
                    using var request = make();
                    request.RequestUri = new Uri(root, "api/v1/runtime/" + request.RequestUri!.OriginalString);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.MintAsync(principal, HttpRunReaderOptions.Audience, ct));
                    var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        return response;
                    }

                    var status = (int)response.StatusCode;
                    response.Dispose();
                    if (status < 500 && status != 408 && status != 429)
                    {
                        // A refusal is not mended by a retry: the token, the list of runtime hosts or the address is wrong.
                        throw Unavailable(status == 404
                            ? $"it answered 404 to a request for {what}: {appsPart} is not an apps part's address"
                            : $"it answered {status} to a request for {what}");
                    }

                    failure = $"it answered {status} to a request for {what}";
                }
                catch (HttpRequestException exception)
                {
                    failure = $"it could not be reached for {what} ({exception.HttpRequestError})";
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    failure = $"it did not answer a request for {what} in {options.Timeout.TotalSeconds:0.#} seconds";
                }
            }

            if (attempt >= tries)
            {
                throw Unavailable(failure);
            }

            await Task.Delay(options.RetryDelay * Math.Pow(2, attempt - 1), time, ct);
        }
    }

    public static PlaneException Unavailable(string why) =>
        new(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The apps part is unavailable to the runtime: {why}.") with
        {
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["part"] = "apps" },
        });
}

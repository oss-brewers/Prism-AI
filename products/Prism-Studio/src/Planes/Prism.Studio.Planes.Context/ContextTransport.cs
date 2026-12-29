using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Infrastructure.Security;

namespace Prism.Studio.Planes.Context;

/// <summary>What a call is, for its timeout and whether it is tried again (L06, section 4).</summary>
public enum ContextCallKind
{
    /// <summary>A read: 10 seconds, tried again twice.</summary>
    Read,

    /// <summary>A write: 30 seconds, never tried again by the plane.</summary>
    Write,

    /// <summary>A forwarded request: 100 seconds, never tried again.</summary>
    Forward,

    /// <summary>A stream: no timeout, never tried again.</summary>
    Stream,
}

/// <summary>The HTTP handler of the bindings over HTTP; one for the process, replaceable by a test.</summary>
public sealed class ContextHttpHandler(HttpMessageHandler handler)
{
    /// <summary>A handler of the process's own: connections renewed every two minutes so that a moved address is followed; no redirect is followed,
    /// so that a binding cannot be led off the operator's list.</summary>
    public ContextHttpHandler()
        : this(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2), AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None })
    {
    }

    /// <summary>The handler.</summary>
    public HttpMessageHandler Handler { get; } = handler;
}

/// <summary>The one way a call reaches Prism-RAG, for both bindings (L06, sections 2 and 4): the binding's address or the embedded pipeline, the
/// person's token for the audience <c>prism-rag</c> in <c>Authorization</c>, <c>traceparent</c>, the timeout of the kind of call, retries of reads,
/// and the binding's own circuit. Prism-RAG's refusals become Studio's errors.</summary>
public sealed partial class ContextTransport(
    IContextBindingSource bindings,
    IServiceTokenSource tokens,
    ContextPlaneOptions options,
    ContextHttpHandler http,
    TimeProvider time,
    ILogger<ContextTransport> logger,
    IWorkspaceSecretReader? credentials = null,
    IEmbeddedContextHost? embedded = null) : IDisposable
{
    /// <summary>The audience of a token for Prism-RAG.</summary>
    public const string Audience = "prism-rag";

    /// <summary>The address an in-process request is made to; no socket is opened for it.</summary>
    public static readonly Uri InProcessBase = new("http://prism-rag.in-process/");

    private readonly ConcurrentDictionary<(string Workspace, string Binding), ContextBreaker> _breakers = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _known = new(StringComparer.Ordinal);
    private readonly HttpMessageInvoker _overHttp = new(http.Handler, disposeHandler: false);
    private readonly Lazy<HttpMessageInvoker?> _inProcess = new(() => embedded is null ? null : new HttpMessageInvoker(new PipelineMessageHandler(embedded)));

    /// <inheritdoc />
    public void Dispose()
    {
        _overHttp.Dispose();
        if (_inProcess.IsValueCreated)
        {
            _inProcess.Value?.Dispose();
        }
    }

    /// <summary>Whether this process embeds Prism-RAG, so that an in-process binding can be called.</summary>
    public bool EmbedsPrismRag => embedded is not null;

    /// <summary>The bindings of a workspace this process last read.</summary>
    public IReadOnlyList<string> Known(WorkspaceId workspace) => _known.TryGetValue(workspace.Value, out var known) ? known : [];

    /// <summary>The circuit of a binding.</summary>
    public ContextBreaker Breaker(WorkspaceId workspace, string binding) =>
        _breakers.GetOrAdd((workspace.Value, binding), _ => new ContextBreaker(options.BreakerFailures, options.BreakerOpenFor, time));

    /// <summary>The bindings whose circuit is open now.</summary>
    public int OpenCircuits => _breakers.Values.Count(b => b.IsOpen);

    /// <summary>The workspace's binding; <c>studio.not_found</c> when it has none of that slug.</summary>
    public async ValueTask<ContextBinding> ResolveAsync(WorkspaceId workspace, string binding, CancellationToken ct)
    {
        var all = await bindings.ListAsync(workspace, ct);
        _known[workspace.Value] = [.. all.Select(b => b.Slug)];
        return all.FirstOrDefault(b => b.Slug == binding)
            ?? throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, $"The workspace has no context binding '{binding}'."));
    }

    /// <summary>Sends a request to a binding's Prism-RAG as the principal and answers its response, whatever its status but a server error, which is
    /// counted against the binding's circuit and, for a read, tried again. A server error of a forwarded request or a stream is answered as it came.</summary>
    /// <param name="by">Who the call is for; the token carries their workspace, subject and groups.</param>
    /// <param name="binding">The binding.</param>
    /// <param name="make">Makes the request, with a path relative to Prism-RAG's root; called again for each try.</param>
    /// <param name="kind">The kind of call.</param>
    /// <param name="ct">Cancels the call.</param>
    public async Task<HttpResponseMessage> SendAsync(Principal by, ContextBinding binding, Func<HttpRequestMessage> make, ContextCallKind kind, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(make);
        var (invoker, root) = Route(binding);
        var breaker = Breaker(by.Workspace, binding.Slug);
        if (!breaker.TryEnter())
        {
            throw Unavailable(binding, "Prism-RAG has failed repeatedly and its circuit is open; it is tried again shortly.");
        }

        var tries = kind == ContextCallKind.Read ? 1 + Math.Max(0, options.ReadRetries) : 1;
        for (var attempt = 1; ; attempt++)
        {
            var request = make();
            var timeout = kind switch
            {
                ContextCallKind.Read => options.ReadTimeout,
                ContextCallKind.Write => options.WriteTimeout,
                ContextCallKind.Forward => options.ForwardTimeout,
                _ => Timeout.InfiniteTimeSpan,
            };
            var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout != Timeout.InfiniteTimeSpan)
            {
                limit.CancelAfter(timeout);
            }

            string? failure;
            try
            {
                request.RequestUri = new Uri(root, request.RequestUri!.OriginalString.TrimStart('/'));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(by, binding, ct));
                if (Activity.Current is { } activity && !request.Headers.Contains("traceparent"))
                {
                    request.Headers.TryAddWithoutValidation("traceparent", activity.Id);
                }

                var response = await invoker.SendAsync(request, limit.Token);
                if ((int)response.StatusCode < 500)
                {
                    breaker.Succeeded();
                    return Owning(response, limit);
                }

                if (kind is ContextCallKind.Forward or ContextCallKind.Stream)
                {
                    breaker.Failed();
                    return Owning(response, limit);
                }

                failure = $"Prism-RAG answered {(int)response.StatusCode}.";
                response.Dispose();
            }
            catch (HttpRequestException exception)
            {
                failure = exception.HttpRequestError == HttpRequestError.Unknown ? "Prism-RAG could not be reached." : $"Prism-RAG could not be reached ({exception.HttpRequestError}).";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failure = $"Prism-RAG did not answer in {timeout.TotalSeconds:0} seconds.";
            }
            catch
            {
                limit.Dispose();
                request.Dispose();
                throw;
            }

            limit.Dispose();
            request.Dispose();
            if (attempt >= tries)
            {
                breaker.Failed();
                LogUnavailable(logger, by.Workspace.Value, binding.Slug, failure);
                throw Unavailable(binding, failure);
            }

            var backoff = options.RetryDelay * Math.Pow(2, attempt - 1) * (0.5 + (RandomNumberGenerator.GetInt32(1000) / 1000.0));
            await Task.Delay(backoff, time, ct);
        }
    }

    /// <summary>Reads a successful response as JSON, or throws the error Prism-RAG's problem says (L06, section 4).</summary>
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        await EnsureAsync(response, ct);
        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return text.Length == 0 ? default : JsonElement.Parse(text);
    }

    /// <summary>Throws the error of a response that is not a success.</summary>
    public static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotModified)
        {
            return;
        }

        string? code = null, detail = null;
        var retryable = false;
        var fields = new List<FieldError>();
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (text.Length > 0 && JsonElement.Parse(text) is { ValueKind: JsonValueKind.Object } problem)
            {
                code = problem.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                detail = problem.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString()
                    : problem.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                retryable = problem.TryGetProperty("retryable", out var r) && r.ValueKind == JsonValueKind.True;
                if (problem.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                {
                    foreach (var field in errors.EnumerateObject())
                    {
                        foreach (var said in field.Value.ValueKind == JsonValueKind.Array ? field.Value.EnumerateArray() : Enumerable.Empty<JsonElement>())
                        {
                            fields.Add(new FieldError(field.Name, "invalid", said.ToString()));
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // A body that is not a problem: the status decides.
        }

        var status = (int)response.StatusCode;
        var message = detail ?? $"Prism-RAG answered {status}.";
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = "prism-rag" };
        if (code is not null)
        {
            details["componentCode"] = code;
        }

        throw new PlaneException(status switch
        {
            401 or 403 => StudioErrors.Create(StudioErrors.AuthComponentRefused, $"Prism-RAG refused the call: {message}") with { Details = details },
            404 => StudioErrors.Create(StudioErrors.NotFound, message) with { Details = details },
            _ => new Error(code ?? "studio.context.refused", message, KindOf(status)) { Retryable = retryable, Fields = fields, Details = details },
        });
    }

    private static ErrorKind KindOf(int status) => status switch
    {
        400 => ErrorKind.Validation,
        409 => ErrorKind.Conflict,
        412 => ErrorKind.PreconditionFailed,
        413 => ErrorKind.TooLarge,
        422 => ErrorKind.Unprocessable,
        423 => ErrorKind.Locked,
        429 => ErrorKind.Limit,
        _ => ErrorKind.Unprocessable,
    };

    /// <summary>The way to a binding's Prism-RAG and the root its paths are under. An address off the operator's list is refused at every call, so
    /// that a list narrowed after a binding was made is obeyed at once.</summary>
    public (HttpMessageInvoker Invoker, Uri Root) Route(ContextBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        if (binding.Mode == ContextBindingMode.InProcess)
        {
            return _inProcess.Value is { } invoker
                ? (invoker, InProcessBase)
                : throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported,
                    $"The binding '{binding.Slug}' is in process, and this host does not embed Prism-RAG: give a host the role context, or bind Prism-RAG at an address."));
        }

        if (!EndpointAllowList.IsAllowed(binding.Endpoint, options.AllowedEndpoints))
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.AuthForbidden, $"The address of the binding '{binding.Slug}' is not on the operator's list of Prism-RAG addresses."));
        }

        var root = binding.Endpoint!.ToString();
        return (_overHttp, new Uri(root.EndsWith('/') ? root : root + "/", UriKind.Absolute));
    }

    private async ValueTask<string> TokenAsync(Principal by, ContextBinding binding, CancellationToken ct)
    {
        if (binding.Mode == ContextBindingMode.Http && binding.CredentialSecret is { } name)
        {
            // The credential is read by its name at every call (STU-SEC-3): a rotated secret is used at the next call.
            var reader = credentials ?? throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "This host cannot read secrets, and the binding names a credential."));
            byte[] key;
            try
            {
                key = Convert.FromBase64String(await reader.ReadAsync(by.Workspace, name, ct));
            }
            catch (FormatException)
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"The binding's credential '{name}' is not a key in base64.") with { Retryable = false });
            }

            return key.Length < 32
                ? throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"The binding's credential '{name}' is shorter than 256 bits.") with { Retryable = false })
                : await tokens.MintSharedAsync(by, Audience, key, ct);
        }

        return await tokens.MintAsync(by, Audience, ct);
    }

    private static PlaneException Unavailable(ContextBinding binding, string why) =>
        new(StudioErrors.Create(StudioErrors.ContextUnavailable, $"The context binding '{binding.Slug}' is unavailable: {why}"));

    private static HttpResponseMessage Owning(HttpResponseMessage response, CancellationTokenSource limit)
    {
        // The timeout lives as long as the body: a forwarded body is read after the plane has answered.
        response.Content = new OwnedContent(response.Content, limit);
        return response;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The context binding {Binding} of workspace {Workspace} is unavailable: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string workspace, string binding, string reason);

    /// <summary>A response's content that disposes what it owns with itself.</summary>
    private sealed class OwnedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly IDisposable _owned;

        public OwnedContent(HttpContent inner, IDisposable owned)
        {
            _inner = inner;
            _owned = owned;
            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => _inner.CopyToAsync(stream);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => _inner.CopyToAsync(stream, cancellationToken);

        protected override Task<Stream> CreateContentReadStreamAsync() => _inner.ReadAsStreamAsync();

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) => _inner.ReadAsStreamAsync(cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _owned.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

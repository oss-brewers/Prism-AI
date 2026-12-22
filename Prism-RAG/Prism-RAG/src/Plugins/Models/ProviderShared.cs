using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;

namespace PrismRag.Plugins.Models.Shared;

// What the model plugins on a vendor's own SDK share (WP-9.5): one source, linked into the Anthropic, Google and Bedrock
// plugins, as each SDK takes an HttpClient of the plugin's making but throws errors of its own kind.

/// <summary>
/// The HTTP client of a provider instance. With the host's factory it has the instance's resilience pipeline and the
/// guard against private addresses beneath the plugin's handler; without one, as in a plugin's own tests, it has only
/// the handler.
/// </summary>
internal static class ProviderHttp
{
    /// <summary>The setting of an instance's timeout, in seconds.</summary>
    public const string TimeoutSetting = "timeoutSeconds";

    /// <summary>How long a request may take when the instance does not say.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(100);

    /// <summary>A client whose outermost handler is the one given.</summary>
    public static HttpClient Client(ProviderInstance instance, IProviderHttpClientFactory? factory, DelegatingHandler handler)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(handler);
        HttpClient http;
        if (factory is not null)
        {
            http = factory.CreateClient(instance, handler);
        }
        else
        {
            handler.InnerHandler = new SocketsHttpHandler();
            http = new HttpClient(handler, disposeHandler: true);
        }

        http.Timeout = TimeoutOf(instance);
        return http;
    }

    /// <summary>The instance's timeout: its <c>timeoutSeconds</c> setting, or 100 seconds.</summary>
    public static TimeSpan TimeoutOf(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Setting(instance, TimeoutSetting) is { } text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : DefaultTimeout;
    }

    /// <summary>A setting of the instance, or null when it is not set.</summary>
    public static string? Setting(ProviderInstance instance, string name)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Settings.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }
}

/// <summary>
/// The outermost handler of a provider's HTTP client. It puts the instance's key on each request, read from the secret
/// store once, in the header the provider expects, replacing what the SDK sent, and turns an error status into the port
/// failure it is, with the delay the provider asks for, before the SDK reads it. The failure travels inside an
/// <see cref="HttpRequestException"/>, which every SDK lets through or wraps, and <see cref="ProviderErrors"/> finds it.
/// </summary>
internal sealed class ProviderHttpHandler : DelegatingHandler
{
    private readonly ISecretStore _secrets;
    private readonly SecretRef? _credential;
    private readonly Action<HttpRequestMessage, string>? _authenticate;
    private readonly Func<string, TimeSpan?>? _retryDelayInBody;
    private readonly string _provider;
    private Task<string>? _key;

    /// <summary>A handler for the provider named, which applies the key with <paramref name="authenticate"/> when the instance has one.</summary>
    public ProviderHttpHandler(string provider, ISecretStore secrets, SecretRef? credential, Action<HttpRequestMessage, string>? authenticate, Func<string, TimeSpan?>? retryDelayInBody = null)
    {
        _provider = provider;
        _secrets = secrets;
        _credential = credential;
        _authenticate = authenticate;
        _retryDelayInBody = retryDelayInBody;
    }

    /// <summary>Sets a header to the key, removing what the SDK put there.</summary>
    public static Action<HttpRequestMessage, string> Header(string name, string? scheme = null) => (request, key) =>
    {
        request.Headers.Remove(name);
        if (!string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Authorization = null;
        }

        request.Headers.TryAddWithoutValidation(name, scheme is null ? key : $"{scheme} {key}");
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_credential is { } reference && _authenticate is not null)
        {
            _authenticate(request, await KeyAsync(reference, cancellationToken).ConfigureAwait(false));
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        using (response)
        {
            var body = response.Content is null ? string.Empty : await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var failure = ProviderErrors.FromStatus(_provider, (int)response.StatusCode, RetryAfter(response) ?? (_retryDelayInBody?.Invoke(body)), Detail(body));
            throw new HttpRequestException(failure.Message, failure, response.StatusCode);
        }
    }

    /// <summary>The delay an answer asks for, in <c>retry-after-ms</c> or <c>Retry-After</c> (seconds or a date).</summary>
    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Headers.TryGetValues("retry-after-ms", out var values) && double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms >= 0)
        {
            return TimeSpan.FromMilliseconds(ms);
        }

        return response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - TimeProvider.System.GetUtcNow() is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero,
            _ => null,
        };
    }

    // The provider's own words, when its error body has a message: never the request, which may hold content.
    private static string? Detail(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            var error = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var inner) ? inner : root;
            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString();
            }

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var top) && top.ValueKind == JsonValueKind.String)
            {
                return top.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private async Task<string> KeyAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        // One reveal serves every request of the client, as every reveal is audited; a reveal that failed is tried again.
        var reveal = Volatile.Read(ref _key) ?? Interlocked.CompareExchange(ref _key, StartRevealAsync(reference, CancellationToken.None), null) ?? _key!;
        try
        {
            return await reveal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _ = Interlocked.CompareExchange(ref _key, null, reveal);
            throw new HttpRequestException("The credential of the provider instance could not be read.", new PermanentPortException("The credential of the provider instance could not be read from the secret store.", exception));
        }
    }

    // A store that throws before it returns a task fails the same way as one whose task fails, so the caller sees one shape of failure.
    private Task<string> StartRevealAsync(SecretRef reference, CancellationToken cancellationToken)
    {
        try
        {
            return _secrets.RevealAsync(reference, cancellationToken);
        }
        catch (Exception exception)
        {
            return Task.FromException<string>(exception);
        }
    }
}

/// <summary>Turns what a provider's SDK and HTTP throw into the platform's port failures.</summary>
internal static class ProviderErrors
{
    /// <summary>The failure an HTTP status of the provider is.</summary>
    public static PortException FromStatus(string provider, int status, TimeSpan? retryAfter, string? detail = null)
    {
        var said = detail is { Length: > 0 } ? $" {Shorten(detail)}" : string.Empty;
        var code = status.ToString(CultureInfo.InvariantCulture);
        return status switch
        {
            401 or 403 => new AuthenticationPortException($"{provider} refused the credentials ({code}).{said}"),
            429 => new ThrottledPortException($"{provider} is limiting requests.{said}", retryAfter ?? TimeSpan.FromSeconds(1)),
            408 => new TimeoutPortException($"{provider} timed out the request (408)."),
            >= 500 => new TransientPortException($"{provider} failed ({code}).{said}"),
            _ => new PermanentPortException($"{provider} refused the request ({code}).{said}"),
        };
    }

    /// <summary>
    /// The failure an exception becomes, or null when it stays as it is: a port failure the handler raised, wherever
    /// the SDK wrapped it; a cancellation the caller asked for, as a cancellation; a dropped connection, a timeout, an
    /// answer that cannot be read. <paramref name="sdk"/> maps the SDK's own exceptions.
    /// </summary>
    public static Exception? Map(string provider, Exception exception, CancellationToken cancellationToken, Func<Exception, PortException?>? sdk = null)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is PortException)
        {
            return null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            // An SDK may wrap the caller's cancellation in an error of its own; it stays a cancellation.
            return exception is OperationCanceledException ? null : new OperationCanceledException("The call was cancelled.", exception, cancellationToken);
        }

        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is PortException port)
            {
                return port;
            }
        }

        if (sdk?.Invoke(exception) is { } mapped)
        {
            return mapped;
        }

        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            switch (inner)
            {
                case OperationCanceledException or TimeoutException:
                    return new TimeoutPortException($"{provider} did not answer in time.", exception);
                case HttpRequestException or IOException:
                    return new TransientPortException($"{provider} could not be reached.", exception);
                case JsonException or FormatException:
                    return new PermanentPortException($"{provider}'s answer could not be read.", exception);
            }
        }

        return exception is InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException
            ? new PermanentPortException($"{provider}'s answer could not be read.", exception)
            : null;
    }

    private static string Shorten(string text) => text.Length <= 300 ? text : text[..300] + "…";
}

/// <summary>Applies a provider's error mapping to a chat client, to its streams too.</summary>
internal sealed class ProviderErrorChatClient(IChatClient inner, Func<Exception, CancellationToken, Exception?> map, IDisposable? owned = null) : DelegatingChatClient(inner)
{
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            owned?.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IAsyncEnumerator<ChatResponseUpdate> enumerator;
        try
        {
            enumerator = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception exception) when (map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }

        try
        {
            while (true)
            {
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                    {
                        yield break;
                    }
                }
                catch (Exception exception) when (map(exception, cancellationToken) is { } mapped)
                {
                    throw mapped;
                }

                yield return enumerator.Current;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Applies a provider's error mapping to an embedding generator, and refuses an empty request before it is sent.</summary>
internal sealed class ProviderErrorEmbeddingGenerator(IEmbeddingGenerator<string, Embedding<float>> inner, Func<Exception, CancellationToken, Exception?> map, IDisposable? owned = null)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            owned?.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var inputs = values as IReadOnlyList<string> ?? [.. values];
        if (inputs.Count == 0)
        {
            throw new ArgumentException("An embedding request needs at least one input.", nameof(values));
        }

        try
        {
            return await base.GenerateAsync(inputs, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }
}

/// <summary>Disposes what a client of a provider was made from, the SDK's client and its HTTP client, in order.</summary>
internal sealed class OwnedResources(params IDisposable?[] resources) : IDisposable
{
    public void Dispose()
    {
        foreach (var resource in resources)
        {
            resource?.Dispose();
        }
    }
}

/// <summary>Checks a provider with its cheapest call: how long the call took, or why it failed.</summary>
internal static class ProviderChecks
{
    /// <summary>Runs the call and reports it as a connection check.</summary>
    public static async Task<ConnectionCheck> CheckAsync(Func<CancellationToken, Task> call, Func<Exception, CancellationToken, Exception?> map, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(map);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await call(cancellationToken).ConfigureAwait(false);
            return ConnectionCheck.Success(System.Diagnostics.Stopwatch.GetElapsedTime(started));
        }
        catch (Exception exception) when (map(exception, cancellationToken) is { } mapped && mapped is not OperationCanceledException)
        {
            return ConnectionCheck.Failure(mapped.Message);
        }
        catch (PortException exception)
        {
            return ConnectionCheck.Failure(exception.Message);
        }
    }
}

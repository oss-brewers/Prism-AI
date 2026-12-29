using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Studio.Extensions;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Plugins.Channels;

/// <summary>
/// What the platforms share: their settings and secrets (the settings their schema marks <c>"format": "secret"</c>, which Studio reads from the
/// secret store and hands over in <see cref="ChannelConfig.Secrets"/>), their HTTP calls through the guarded client with the platform's answers as
/// <see cref="ChannelFailureException"/>, signatures, and the WebSocket of a long-lived connection.
/// </summary>
internal static class ChannelSupport
{
    /// <summary>The wait when a platform asks to wait without saying how long.</summary>
    public static readonly TimeSpan DefaultRetryAfter = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A setting as text, or null when it is missing or blank.</summary>
    public static string? Setting(ChannelConfig config, string name) =>
        config.Settings.ValueKind == JsonValueKind.Object && config.Settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    /// <summary>A secret setting, or null when none was given.</summary>
    public static string? Secret(ChannelConfig config, string name) => config.Secrets.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    /// <summary>A secret setting the call needs.</summary>
    public static string RequireSecret(ChannelConfig config, string name, string platform) =>
        Secret(config, name) ?? throw new ChannelFailureException(ChannelFailureKind.Authentication, $"{platform} needs the setting {name}.");

    /// <summary>A setting that is a base address, without its trailing slash, or the default.</summary>
    public static string BaseUrl(ChannelConfig config, string name, string fallback) => (Setting(config, name) ?? fallback).TrimEnd('/');

    /// <summary>The issues of the settings and secrets a channel needs, one per missing name.</summary>
    public static ChannelIssue[] Missing(ChannelConfig config, IEnumerable<string> settings, IEnumerable<string> secrets) =>
    [
        .. settings.Where(name => Setting(config, name) is null).Select(name => new ChannelIssue(name, "Give this setting.")),
        .. secrets.Where(name => Secret(config, name) is null).Select(name => new ChannelIssue(name, "Give this secret.")),
    ];

    /// <summary>The failure of a kind.</summary>
    public static ChannelFailureException Failure(ChannelFailureKind kind, string message, TimeSpan? retryAfter = null) => new(kind, message) { RetryAfter = retryAfter };

    /// <summary>
    /// Sends a request and reads its JSON answer. An unsuccessful answer is a <see cref="ChannelFailureException"/>: the platform's own reading of its
    /// body first (<paramref name="refine"/>), then a rate limit with the wait its <c>Retry-After</c> or its body's <c>retry_after</c> gives, then the
    /// failure its status is.
    /// </summary>
    public static async Task<JsonElement> SendAsync(GuardedHttpClientFactory clients, HttpMethod method, string url, object? body, AuthenticationHeaderValue? authorization,
        TimeProvider clock, CancellationToken cancellationToken, Func<JsonElement, ChannelFailureException?>? refine = null)
    {
        using var client = clients.CreateClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(clients.Options.Timeout);
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Absolute))
        {
            Content = body switch
            {
                null => null,
                IReadOnlyDictionary<string, string> form => new FormUrlEncodedContent(form),
                _ => new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json"),
            },
        };
        request.Headers.Authorization = authorization;
        var what = $"The platform at {request.RequestUri?.Host}";
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OutboundBlockedException failure)
        {
            throw new ChannelFailureException(ChannelFailureKind.Permanent, $"{what} may not be reached: {failure.Message}", failure);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or TimeoutException or IOException && !cancellationToken.IsCancellationRequested)
        {
            throw new ChannelFailureException(ChannelFailureKind.Transient, $"{what} could not be reached: {failure.Message}", failure);
        }

        using (response)
        {
            var (text, _) = await CappedContent.ReadAsStringAsync(response, 1024 * 1024, cancellationToken).ConfigureAwait(false);
            var answer = ParseOrEmpty(text);
            if (response.IsSuccessStatusCode)
            {
                return answer;
            }

            if (refine?.Invoke(answer) is { } refined)
            {
                throw refined;
            }

            throw FailureOf(response, answer, what, clock);
        }
    }

    /// <summary>The failure an unsuccessful answer is, by its status.</summary>
    public static ChannelFailureException FailureOf(HttpResponseMessage response, JsonElement answer, string what, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(response);
        var status = (int)response.StatusCode;
        return response.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => Failure(ChannelFailureKind.Throttled, $"{what} asks to wait (429).", RetryAfterOf(response, clock) ?? RetryAfterOf(answer) ?? DefaultRetryAfter),
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Failure(ChannelFailureKind.Authentication, $"{what} refused the channel's credentials ({status})."),
            HttpStatusCode.RequestTimeout => Failure(ChannelFailureKind.Transient, $"{what} timed out ({status})."),
            _ when status >= 500 => Failure(ChannelFailureKind.Transient, $"{what} failed ({status})."),
            _ => Failure(ChannelFailureKind.Permanent, $"{what} refused the call ({status})."),
        };
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response, TimeProvider clock) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } => delta,
        { Date: { } date } => date - clock.GetUtcNow() is { } wait && wait > TimeSpan.Zero ? wait : TimeSpan.Zero,
        _ => null,
    };

    /// <summary>The wait a body asks for in seconds, as <c>retry_after</c> at its root or under <c>parameters</c>; at least a second.</summary>
    public static TimeSpan? RetryAfterOf(JsonElement body)
    {
        foreach (var holder in new[] { body, Child(body, "parameters") ?? default })
        {
            if (holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty("retry_after", out var value) && value.ValueKind == JsonValueKind.Number)
            {
                return TimeSpan.FromSeconds(Math.Max(1, value.GetDouble()));
            }
        }

        return null;
    }

    /// <summary>A JSON text as an element, or an empty object when it is not JSON.</summary>
    public static JsonElement ParseOrEmpty(string text)
    {
        try
        {
            return text.Length == 0 ? EmptyObject() : JsonElement.Parse(text).Clone();
        }
        catch (JsonException)
        {
            return EmptyObject();
        }
    }

    /// <summary>A body as JSON, or null when it is not.</summary>
    public static JsonElement? ParseBody(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A property as text: a string, or a number's digits; null otherwise.</summary>
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    /// <summary>A property that is not null.</summary>
    public static JsonElement? Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>The items of an array property; none when it is not one.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>The lower-case hex HMAC-SHA256 of data under a key.</summary>
    public static string HmacHex(string key, ReadOnlySpan<byte> data) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), data));

    /// <summary>Compares two texts in constant time.</summary>
    public static bool SameText(string? expected, string? given) =>
        expected is not null && given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given));

    /// <summary>A header of a request, or null.</summary>
    public static string? Header(InboundHttpRequest request, string name)
    {
        if (request.Headers.TryGetValue(name, out var value) && value.Length > 0)
        {
            return value;
        }

        // A dictionary that compares names with regard to case is searched by hand.
        return request.Headers.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value is { Length: > 0 } found ? found : null;
    }

    /// <summary>A time in seconds since the epoch, as the platforms give it, with or without a fraction.</summary>
    public static DateTimeOffset FromUnixSeconds(string? seconds, TimeProvider clock) =>
        double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(value * 1000))
            : clock.GetUtcNow();

    /// <summary>A text with the links of buttons written after it, for a platform that has no buttons.</summary>
    public static string WithLinks(OutboundMessage message) =>
        message.Buttons.Count == 0 ? message.Text : $"{message.Text}\n\n{string.Join('\n', message.Buttons.Select(button => $"{button.Label}: {button.Url}"))}";

    /// <summary>Reads one text message of a WebSocket; null when the platform closed it.</summary>
    public static async Task<string?> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            await message.WriteAsync(buffer.AsMemory(0, result.Count), cancellationToken).ConfigureAwait(false);
            if (message.Length > 4 * 1024 * 1024)
            {
                throw new ChannelFailureException(ChannelFailureKind.Permanent, "The platform sent a message larger than 4 MB.");
            }

            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }
    }

    /// <summary>Sends one text message over a WebSocket, one at a time.</summary>
    public static async Task SendAsync(WebSocket socket, object payload, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        var text = JsonSerializer.Serialize(payload, Json);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static JsonElement EmptyObject() => JsonElement.Parse("{}");
}

/// <summary>
/// A long-lived connection that runs a loop until it is disposed or the platform ends it: its <see cref="Completion"/> completes when it was closed,
/// and faults with the reason when the platform dropped it.
/// </summary>
internal sealed class LoopConnection : IChannelConnection
{
    private readonly CancellationTokenSource _closing = new();
    private readonly IAsyncDisposable? _resource;
    private int _disposed;

    private LoopConnection(IAsyncDisposable? resource) => _resource = resource;

    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Starts the loop; it is given the token that is cancelled when the connection is disposed.</summary>
    public static LoopConnection Start(Func<CancellationToken, Task> loop, IAsyncDisposable? resource = null)
    {
        ArgumentNullException.ThrowIfNull(loop);
        var connection = new LoopConnection(resource);
        var token = connection._closing.Token;
        connection.Completion = Task.Run(() => RunAsync(loop, token), CancellationToken.None);
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _closing.CancelAsync().ConfigureAwait(false);
        try
        {
            await Completion.ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ChannelFailureException or OperationCanceledException or WebSocketException)
        {
            // Closed by Studio: how the loop ended no longer matters.
        }

        if (_resource is not null)
        {
            await _resource.DisposeAsync().ConfigureAwait(false);
        }

        _closing.Dispose();
    }

    private static async Task RunAsync(Func<CancellationToken, Task> loop, CancellationToken token)
    {
        try
        {
            await loop(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Closed by Studio.
        }
        catch (WebSocketException failure)
        {
            throw new ChannelFailureException(ChannelFailureKind.Transient, $"The platform dropped the connection: {failure.Message}", failure);
        }
    }
}

/// <summary>A WebSocket opened through the outbound guard, so that its address is checked as any other call's, with the gate that keeps its sends
/// one at a time; disposing it closes the socket.</summary>
internal sealed class SocketLease : IAsyncDisposable
{
    private readonly HttpMessageInvoker _invoker;

    private SocketLease(OutboundHttpOptions options) =>
        _invoker = new HttpMessageInvoker(new SocketsHttpHandler { ConnectCallback = new OutboundGuard(options).ConnectAsync }, disposeHandler: true);

    public ClientWebSocket Socket { get; } = new();

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public static async Task<SocketLease> OpenAsync(GuardedHttpClientFactory clients, Uri address, CancellationToken cancellationToken)
    {
        var lease = new SocketLease(clients.Options);
        try
        {
            await lease.Socket.ConnectAsync(address, lease._invoker, cancellationToken).ConfigureAwait(false);
            return lease;
        }
        catch (Exception failure) when (failure is WebSocketException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw new ChannelFailureException(ChannelFailureKind.Transient, $"The platform's connection at {address.Host} could not be opened: {failure.Message}", failure);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task SendAsync(object payload, CancellationToken cancellationToken) => ChannelSupport.SendAsync(Socket, payload, Gate, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Socket.State == WebSocketState.Open)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "closing", timeout.Token).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is WebSocketException or OperationCanceledException)
            {
                // The platform has gone already.
            }
        }

        Socket.Dispose();
        _invoker.Dispose();
        Gate.Dispose();
    }
}

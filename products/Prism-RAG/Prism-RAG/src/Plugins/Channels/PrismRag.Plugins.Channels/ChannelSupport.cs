using System.Globalization;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;

namespace PrismRag.Plugins.Channels;

/// <summary>
/// What the channels share: their settings, their secrets (the fields of their schema whose format is <c>secret</c>,
/// which the platform keeps together in the secret store as one JSON object), their HTTP calls through the guarded
/// client with the platform's answers as the port's failures, signatures, and the WebSocket of a long-lived connection.
/// </summary>
internal static class ChannelSupport
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A setting as text, or null when it is missing or blank.</summary>
    public static string? Setting(ChannelConfig config, string name) =>
        config.Settings.ValueKind == JsonValueKind.Object && config.Settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text.Trim()
            : null;

    /// <summary>A setting that is a base address, without its trailing slash, or the default.</summary>
    public static string BaseUrl(ChannelConfig config, string name, string fallback) => (Setting(config, name) ?? fallback).TrimEnd('/');

    /// <summary>
    /// The channel's secrets by name: the JSON object the platform keeps for the schema's secret fields, or, for a secret
    /// given as one value, that value under <paramref name="single"/>.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> SecretsAsync(ISecretStore secrets, ChannelConfig config, string single, CancellationToken cancellationToken)
    {
        if (config.Credential is not { } reference)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var value = await secrets.RevealAsync(reference, cancellationToken).ConfigureAwait(false);
        if (value.TrimStart().StartsWith('{', StringComparison.Ordinal))
        {
            try
            {
                using var document = JsonDocument.Parse(value);
                return document.RootElement.EnumerateObject()
                    .Where(property => property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 })
                    .ToDictionary(property => property.Name, property => property.Value.GetString()!, StringComparer.Ordinal);
            }
            catch (JsonException)
            {
                // A secret that merely begins with a brace is one value.
            }
        }

        return new Dictionary<string, string>(StringComparer.Ordinal) { [single] = value };
    }

    /// <summary>The issues of the settings and secrets a channel needs, one per missing name.</summary>
    public static IReadOnlyList<ValidationIssue> Missing(ChannelConfig config, IReadOnlyDictionary<string, string> secrets, IEnumerable<string> settings, IEnumerable<string> secretNames) =>
    [
        .. settings.Where(name => Setting(config, name) is null).Select(name => new ValidationIssue(name, "Give this setting.")),
        .. secretNames.Where(name => !secrets.ContainsKey(name)).Select(name => new ValidationIssue(name, "Give this secret.")),
    ];

    /// <summary>The guarded client of a channel.</summary>
    public static HttpClient Client(IGuardedHttpClientFactory clients, string channel) => clients.CreateClient($"channel:{channel}");

    /// <summary>
    /// Sends a request and reads its JSON answer. An unsuccessful answer is the port's failure: the platform's own reading
    /// of its body first (<paramref name="refine"/>), then a rate limit with the wait its <c>Retry-After</c> or its body's
    /// <c>retry_after</c> gives, then the failure its status is.
    /// </summary>
    public static async Task<JsonElement> SendAsync(HttpClient client, HttpMethod method, string url, object? body, AuthenticationHeaderValue? authorization, TimeProvider clock, CancellationToken cancellationToken, Func<JsonElement, PortException?>? refine = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(url, UriKind.Absolute))
        {
            Content = body switch
            {
                null => null,
                IReadOnlyDictionary<string, string> form => new FormUrlEncodedContent(form),
                _ => new StringContent(JsonSerializer.Serialize(body, _json), Encoding.UTF8, "application/json"),
            },
        };
        request.Headers.Authorization = authorization;
        var what = $"The platform at {request.RequestUri?.Host}";
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            throw new TransientPortException($"{what} could not be reached: {failure.Message}", failure);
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

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && response.Headers.RetryAfter is null && RetryAfterOf(answer) is { } wait)
            {
                throw new ThrottledPortException($"{what} asks to wait (429).", wait);
            }

            throw ConnectorHttp.FailureOf(response, what, clock);
        }
    }

    /// <summary>The wait a body asks for in seconds, as <c>retry_after</c> at its root or under <c>parameters</c>.</summary>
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

    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    public static JsonElement? Child(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    public static IEnumerable<JsonElement> Items(JsonElement element, string name) =>
        Child(element, name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    /// <summary>The lower-case hex HMAC-SHA256 of a body under a key.</summary>
    public static string HmacHex(string key, ReadOnlySpan<byte> data) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), data));

    /// <summary>Compares two texts in constant time.</summary>
    public static bool SameText(string? expected, string? given) =>
        expected is not null && given is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given));

    /// <summary>A header of a request, or null.</summary>
    public static string? Header(InboundHttpRequest request, string name) => request.Headers.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    /// <summary>A time in seconds since the epoch, as the platforms give it, with or without a fraction.</summary>
    public static DateTimeOffset FromUnixSeconds(string? seconds, TimeProvider clock) =>
        double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? DateTimeOffset.FromUnixTimeMilliseconds((long)(value * 1000))
            : clock.GetUtcNow();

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
                throw new PermanentPortException("The platform sent a message larger than 4 MB.");
            }

            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }
    }

    /// <summary>Sends one text message over a WebSocket.</summary>
    public static Task SendAsync(WebSocket socket, object payload, SemaphoreSlim gate, CancellationToken cancellationToken) =>
        SendTextAsync(socket, JsonSerializer.Serialize(payload, _json), gate, cancellationToken);

    private static async Task SendTextAsync(WebSocket socket, string text, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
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

    private static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}

/// <summary>
/// A long-lived connection that runs a loop until it is disposed or the platform ends it: its <see cref="Completion"/>
/// completes when it was closed, and faults with the reason when the platform dropped it.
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
        catch (Exception failure) when (failure is PortException or OperationCanceledException or WebSocketException)
        {
            // Closed by us: how the loop ended no longer matters.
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
            // Closed by us.
        }
        catch (WebSocketException failure)
        {
            throw new TransientPortException($"The platform dropped the connection: {failure.Message}", failure);
        }
    }
}

/// <summary>
/// A WebSocket opened through the guarded handler, so that its address is checked as any other call's, with the gate
/// that keeps its sends one at a time; disposing it closes the socket and the handler.
/// </summary>
internal sealed class SocketLease : IAsyncDisposable
{
    private readonly HttpMessageInvoker _invoker;

    private SocketLease(OutboundHttpOptions options) => _invoker = new HttpMessageInvoker(GuardedHttpClientFactory.CreateHandler(options), disposeHandler: true);

    public ClientWebSocket Socket { get; } = new();

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public static async Task<SocketLease> OpenAsync(IGuardedHttpClientFactory clients, Uri address, CancellationToken cancellationToken)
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
            throw new TransientPortException($"The platform's connection at {address.Host} could not be opened: {failure.Message}", failure);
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

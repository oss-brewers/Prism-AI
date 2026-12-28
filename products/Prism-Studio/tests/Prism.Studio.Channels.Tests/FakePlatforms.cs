using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Http;

namespace Prism.Studio.Channels.Tests;

/// <summary>
/// The five chat platforms in one local server, for the channels' tests (moved from Prism-RAG; T9.6): each platform's API as far as the channels use
/// it (identity, sending, tokens, keys, polling), a gateway over WebSocket where the platform has one, the messages each
/// received, a rate limit each can be told to apply, and messages pushed over the open connections.
/// </summary>
public sealed class FakePlatforms : IAsyncDisposable
{
    /// <summary>The bot token of the Discord, Slack and Telegram bots.</summary>
    public static readonly string BotToken = "4242:" + "fake-bot-token";

    /// <summary>The app-level token of Slack's Socket Mode.</summary>
    public static readonly string AppToken = "xapp-" + "fake-app-token";

    /// <summary>The client secret of the Teams bot's app.</summary>
    public static readonly string TeamsPassword = "teams-" + "app-password";

    public const string TeamsAppId = "app-1";
    public const string TeamsAccess = "teams-access";
    public const string WhatsAppPhone = "15550001";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<string, ConcurrentQueue<(string Conversation, string Text)>> _received = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<(string Conversation, string Message, string Text)>> _edits = new(StringComparer.Ordinal);
    private long _messages;
    private readonly ConcurrentDictionary<string, TimeSpan> _throttle = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, Gateway> _gateways = new();
    private readonly ConcurrentQueue<JsonElement> _updates = new();
    private WebApplication? _app;
    private long _sequence;

    /// <summary>The key the Teams tokens are signed with.</summary>
    public RSA TeamsKey { get; } = RSA.Create(2048);

    /// <summary>The address of the server, with a trailing slash.</summary>
    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    /// <summary>The WhatsApp recipients outside the 24-hour window.</summary>
    public ConcurrentDictionary<string, bool> WindowClosed { get; } = new(StringComparer.Ordinal);

    /// <summary>The calls each platform received, by platform and method name.</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>The bodies of the calls, by platform and method name.</summary>
    public ConcurrentDictionary<string, JsonElement> LastBodies { get; } = new(StringComparer.Ordinal);

    public string At(string path) => new Uri(Address, path).ToString();

    public string SocketAt(string path) => At(path).Replace("http://", "ws://", StringComparison.Ordinal);

    public IReadOnlyList<(string Conversation, string Text)> Received(string platform) => _received.TryGetValue(platform, out var queue) ? [.. queue] : [];

    /// <summary>The edits each platform received: the conversation, the message and its new text.</summary>
    public IReadOnlyList<(string Conversation, string Message, string Text)> Edits(string platform) => _edits.TryGetValue(platform, out var queue) ? [.. queue] : [];

    private string NextMessage() => Interlocked.Increment(ref _messages).ToString(CultureInfo.InvariantCulture);

    private void Edited(string platform, string conversation, string message, string text) => _edits.GetOrAdd(platform, _ => new()).Enqueue((conversation, message, text));

    public void ThrottleNext(string platform, TimeSpan wait) => _throttle[platform] = wait;

    public int OpenGateways(string platform) => _gateways.Values.Count(gateway => gateway.Platform == platform);

    /// <summary>Queues a Telegram update for long polling.</summary>
    public void QueueUpdate(object update)
    {
        _updates.Enqueue(JsonSerializer.SerializeToElement(update, _json));
    }

    /// <summary>Pushes an event to the identified gateways of a platform; false when none opened in five seconds.</summary>
    public async Task<bool> PushAsync(string platform, Func<long, object> frame, CancellationToken cancellationToken)
    {
        var until = TimeProvider.System.GetUtcNow().AddSeconds(5);
        while (!_gateways.Values.Any(gateway => gateway.Platform == platform && gateway.Ready))
        {
            if (TimeProvider.System.GetUtcNow() > until)
            {
                return false;
            }

            await Task.Delay(20, cancellationToken);
        }

        foreach (var gateway in _gateways.Values.Where(gateway => gateway.Platform == platform && gateway.Ready))
        {
            try
            {
                await gateway.SendAsync(frame(Interlocked.Increment(ref _sequence)), cancellationToken);
            }
            catch (WebSocketException) when (gateway.Socket.State is not WebSocketState.Open)
            {
                // A client that closed its connection a moment ago is still listed until its handler ends; a platform
                // drops the event for it, as this does.
            }
        }

        return true;
    }

    /// <summary>Sends a frame to every gateway of a platform, as a gateway that asks to reconnect does.</summary>
    public async Task BroadcastAsync(string platform, object frame, CancellationToken cancellationToken)
    {
        foreach (var gateway in _gateways.Values.Where(gateway => gateway.Platform == platform))
        {
            await gateway.SendAsync(frame, cancellationToken);
        }
    }

    /// <summary>A Bot Framework token for the Teams bot, signed with <paramref name="key"/> (the platform's by default).</summary>
    public string TeamsToken(string service, RSA? key = null, string audience = TeamsAppId, TimeSpan? age = null)
    {
        var now = TimeProvider.System.GetUtcNow() - (age ?? TimeSpan.Zero);
        var header = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT", kid = "k1" }));
        var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = "https://api.botframework.com",
            ["aud"] = audience,
            ["nbf"] = now.AddMinutes(-1).ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds(),
            ["serviceurl"] = service,
        }));
        var signature = (key ?? TeamsKey).SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Base64Url.EncodeToString(signature)}";
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _app = builder.Build();
        _app.UseWebSockets();
        MapTeams(_app);
        MapSlack(_app);
        MapDiscord(_app);
        MapTelegram(_app);
        MapWhatsApp(_app);
        await _app.StartAsync();
        Address = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var gateway in _gateways.Values)
        {
            gateway.Close();
        }

        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        TeamsKey.Dispose();
    }

    private static async Task<JsonElement> BodyAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body);
        var text = await reader.ReadToEndAsync(context.RequestAborted);
        return text.Length == 0 ? default : JsonElement.Parse(text).Clone();
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;

    private static bool Bearer(HttpContext context, string token) => context.Request.Headers.Authorization.ToString() == $"Bearer {token}";

    private void Record(string platform, string conversation, string text) => _received.GetOrAdd(platform, _ => new()).Enqueue((conversation, text));

    private bool Throttled(string platform, out TimeSpan wait) => _throttle.TryRemove(platform, out wait);

    private static IResult Limited(HttpContext context, TimeSpan wait)
    {
        context.Response.Headers.RetryAfter = ((int)wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    private void MapTeams(WebApplication app)
    {
        app.MapGet("/teams/openid", () => Results.Json(new { issuer = "https://api.botframework.com", jwks_uri = At("teams/keys") }));
        app.MapGet("/teams/keys", () =>
        {
            var parameters = TeamsKey.ExportParameters(includePrivateParameters: false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", use = "sig", kid = "k1", n = Base64Url.EncodeToString(parameters.Modulus), e = Base64Url.EncodeToString(parameters.Exponent) } } });
        });
        app.MapPost("/teams/token", async (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            Calls.Enqueue("teams.token");
            return form["client_id"] == TeamsAppId && form["client_secret"] == TeamsPassword && form["grant_type"] == "client_credentials"
                ? Results.Json(new { token_type = "Bearer", access_token = TeamsAccess, expires_in = 3600 })
                : Results.Json(new { error = "invalid_client" }, statusCode: 401);
        });
        app.MapPost("/teams/service/v3/conversations/{conversation}/activities", async (string conversation, HttpContext context) =>
        {
            if (!Bearer(context, TeamsAccess))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            if (Throttled("teams", out var wait))
            {
                return Limited(context, wait);
            }

            var body = await BodyAsync(context);
            LastBodies["teams.send"] = body;
            Record("teams", Uri.UnescapeDataString(conversation), Text(body, "text") ?? string.Empty);
            return Results.Json(new { id = "a" + NextMessage() });
        });
        app.MapPut("/teams/service/v3/conversations/{conversation}/activities/{activity}", async (string conversation, string activity, HttpContext context) =>
        {
            if (!Bearer(context, TeamsAccess))
            {
                return Results.StatusCode(StatusCodes.Status401Unauthorized);
            }

            var body = await BodyAsync(context);
            LastBodies["teams.edit"] = body;
            Edited("teams", Uri.UnescapeDataString(conversation), activity, Text(body, "text") ?? string.Empty);
            return Results.Json(new { id = activity });
        });
    }

    private void MapSlack(WebApplication app)
    {
        app.MapPost("/slack/api/{method}", async (string method, HttpContext context) =>
        {
            Calls.Enqueue($"slack.{method}");
            var body = await BodyAsync(context);
            LastBodies[$"slack.{method}"] = body;
            if (method == "apps.connections.open")
            {
                return Bearer(context, AppToken)
                    ? Results.Json(new { ok = true, url = SocketAt("slack/socket") })
                    : Results.Json(new { ok = false, error = "invalid_auth" });
            }

            if (!Bearer(context, BotToken))
            {
                return Results.Json(new { ok = false, error = "invalid_auth" });
            }

            if (method == "chat.postMessage")
            {
                if (Throttled("slack", out var wait))
                {
                    return Limited(context, wait);
                }

                var channel = Text(body, "channel")!;
                Record("slack", Text(body, "thread_ts") is { } thread ? $"{channel}/{thread}" : channel, Text(body, "text") ?? string.Empty);
                return Results.Json(new { ok = true, channel, ts = $"9.{NextMessage()}" });
            }

            if (method == "chat.update")
            {
                Edited("slack", Text(body, "channel")!, Text(body, "ts")!, Text(body, "text") ?? string.Empty);
                return Results.Json(new { ok = true });
            }

            if (method == "users.info")
            {
                return Results.Json(new { ok = true, user = new { id = Text(body, "user"), profile = new { email = $"{Text(body, "user")?.ToLowerInvariant()}@example.com" } } });
            }

            return Results.Json(new { ok = true, user_id = "UBOT" });
        });
        app.Map("/slack/socket", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var gateway = new Gateway("slack", socket) { Ready = true };
            await gateway.SendAsync(new { type = "hello" }, context.RequestAborted);
            await RunAsync(gateway, _ => Task.CompletedTask, context.RequestAborted);
        });
    }

    private void MapDiscord(WebApplication app)
    {
        app.MapGet("/discord/api/users/@me", (HttpContext context) =>
            context.Request.Headers.Authorization.ToString() == $"Bot {BotToken}" ? Results.Json(new { id = "bot", username = "prism" }) : Results.StatusCode(401));
        app.MapGet("/discord/api/gateway/bot", (HttpContext context) =>
            context.Request.Headers.Authorization.ToString() == $"Bot {BotToken}" ? Results.Json(new { url = SocketAt("discord/gateway") }) : Results.StatusCode(401));
        app.MapPost("/discord/api/channels/{channel}/messages", async (string channel, HttpContext context) =>
        {
            if (context.Request.Headers.Authorization.ToString() != $"Bot {BotToken}")
            {
                return Results.StatusCode(401);
            }

            if (Throttled("discord", out var wait))
            {
                return Results.Json(new { message = "You are being rate limited.", retry_after = wait.TotalSeconds, global = false }, statusCode: 429);
            }

            var body = await BodyAsync(context);
            LastBodies["discord.send"] = body;
            Record("discord", channel, Text(body, "content") ?? string.Empty);
            return Results.Json(new { id = "m" + NextMessage() });
        });
        app.MapPatch("/discord/api/channels/{channel}/messages/{message}", async (string channel, string message, HttpContext context) =>
        {
            if (context.Request.Headers.Authorization.ToString() != $"Bot {BotToken}")
            {
                return Results.StatusCode(401);
            }

            var body = await BodyAsync(context);
            LastBodies["discord.edit"] = body;
            Edited("discord", channel, message, Text(body, "content") ?? string.Empty);
            return Results.Json(new { id = message });
        });
        app.Map("/discord/gateway", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            using var gateway = new Gateway("discord", socket);
            await gateway.SendAsync(new { op = 10, d = new { heartbeat_interval = 45000 } }, context.RequestAborted);
            await RunAsync(gateway, async frame =>
            {
                if (Text(frame, "op") == "2" && frame.GetProperty("d").GetProperty("token").GetString() == BotToken)
                {
                    LastBodies["discord.identify"] = frame;
                    await gateway.SendAsync(new { op = 0, t = "READY", s = 1, d = new { user = new { id = "bot" } } }, context.RequestAborted);
                    gateway.Ready = true;
                }
                else if (Text(frame, "op") == "1")
                {
                    Calls.Enqueue("discord.heartbeat");
                    await gateway.SendAsync(new { op = 11 }, context.RequestAborted);
                }
            }, context.RequestAborted);
        });
    }

    private void MapTelegram(WebApplication app)
    {
        app.MapPost("/telegram/{bot}/{method}", async (string bot, string method, HttpContext context) =>
        {
            if (bot != $"bot{BotToken}")
            {
                return Results.Json(new { ok = false, error_code = 401, description = "Unauthorized" }, statusCode: 401);
            }

            Calls.Enqueue($"telegram.{method}");
            var body = await BodyAsync(context);
            LastBodies[$"telegram.{method}"] = body;
            switch (method)
            {
                case "getMe":
                    return Results.Json(new { ok = true, result = new { id = 4242, is_bot = true, username = "prism_bot" } });
                case "sendMessage":
                    if (Throttled("telegram", out var wait))
                    {
                        return Results.Json(new { ok = false, error_code = 429, description = "Too Many Requests", parameters = new { retry_after = (int)wait.TotalSeconds } }, statusCode: 429);
                    }

                    var chat = Text(body, "chat_id")!;
                    Record("telegram", Text(body, "message_thread_id") is { } topic ? $"{chat}/{topic}" : chat, Text(body, "text") ?? string.Empty);
                    return Results.Json(new { ok = true, result = new { message_id = long.Parse(NextMessage(), CultureInfo.InvariantCulture) } });
                case "editMessageText":
                    Edited("telegram", Text(body, "chat_id")!, Text(body, "message_id")!, Text(body, "text") ?? string.Empty);
                    return Results.Json(new { ok = true, result = true });
                case "getUpdates":
                    var offset = body.TryGetProperty("offset", out var given) ? given.GetInt64() : 0;
                    var until = TimeProvider.System.GetUtcNow().AddSeconds(1);
                    List<JsonElement> updates;
                    while ((updates = [.. _updates.Where(update => update.GetProperty("update_id").GetInt64() >= offset)]).Count == 0 && TimeProvider.System.GetUtcNow() < until)
                    {
                        await Task.Delay(20, context.RequestAborted);
                    }

                    return Results.Json(new { ok = true, result = updates });
                default:
                    return Results.Json(new { ok = true, result = true });
            }
        });
    }

    private void MapWhatsApp(WebApplication app)
    {
        app.MapGet("/whatsapp/{phone}", (string phone, HttpContext context) =>
            !Bearer(context, BotToken) ? Results.Json(new { error = new { code = 190, message = "Invalid OAuth access token." } }, statusCode: 401)
            : phone == WhatsAppPhone ? Results.Json(new { display_phone_number = "+1 555 0001", id = phone })
            : Results.Json(new { error = new { code = 100, message = "Unsupported get request." } }, statusCode: 400));
        app.MapPost("/whatsapp/{phone}/messages", async (string phone, HttpContext context) =>
        {
            if (!Bearer(context, BotToken))
            {
                return Results.Json(new { error = new { code = 190, message = "Invalid OAuth access token." } }, statusCode: 401);
            }

            if (Throttled("whatsapp", out var wait))
            {
                return Limited(context, wait);
            }

            var body = await BodyAsync(context);
            LastBodies["whatsapp.send"] = body;
            var to = Text(body, "to")!;
            if (WindowClosed.ContainsKey(to))
            {
                return Results.Json(new { error = new { code = 131047, message = "Re-engagement message" } }, statusCode: 400);
            }

            Record("whatsapp", to, body.GetProperty("text").GetProperty("body").GetString()!);
            return Results.Json(new { messages = new[] { new { id = "wamid." + NextMessage() } } });
        });
    }

    private async Task RunAsync(Gateway gateway, Func<JsonElement, Task> onFrame, CancellationToken cancellationToken)
    {
        _gateways[gateway.Key] = gateway;
        try
        {
            var buffer = new byte[64 * 1024];
            while (gateway.Socket.State == WebSocketState.Open && !gateway.Closing.IsCancellationRequested)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, gateway.Closing.Token);
                var result = await gateway.Socket.ReceiveAsync(buffer, linked.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                await onFrame(JsonElement.Parse(buffer.AsSpan(0, result.Count)).Clone());
            }
        }
        catch (Exception failure) when (failure is OperationCanceledException or WebSocketException)
        {
            // The channel went away, or the test closed the gateway.
        }
        finally
        {
            _gateways.TryRemove(gateway.Key, out _);
        }
    }

    /// <summary>A gateway connection a channel opened.</summary>
    private sealed class Gateway(string platform, WebSocket socket) : IDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public Guid Key { get; } = Guid.NewGuid();

        public string Platform => platform;

        public WebSocket Socket => socket;

        public bool Ready { get; set; }

        public CancellationTokenSource Closing { get; } = new();

        public void Close() => Closing.Cancel();

        public void Dispose()
        {
            Closing.Dispose();
            _gate.Dispose();
        }

        public async Task SendAsync(object frame, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(frame, _json), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}

/// <summary>The guarded clients, allowed to reach the local server or not.</summary>
public static class LocalClients
{
    private static readonly Lazy<GuardedHttpClientFactory> LocalFactory = new(() => new GuardedHttpClientFactory(new OutboundHttpOptions { AllowPrivateNetworks = true }));
    private static readonly Lazy<GuardedHttpClientFactory> GuardedFactory = new(() => new GuardedHttpClientFactory(new OutboundHttpOptions()));

    /// <summary>Clients that reach the local server.</summary>
    public static GuardedHttpClientFactory Local => LocalFactory.Value;

    /// <summary>Clients that the guard keeps from private addresses, as in production.</summary>
    public static GuardedHttpClientFactory Guarded => GuardedFactory.Value;
}

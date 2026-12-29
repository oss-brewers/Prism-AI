using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Prism.Studio.E2E.Tests;

/// <summary>A model behind Prism Gateway for the end-to-end tier: an endpoint that speaks OpenAI's chat completions, answering each request with
/// the next scripted turn (a tool call or a text), streamed or not; and the orders service its tools call. It records what it was asked.</summary>
public sealed class ScriptedModelServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<Turn> _turns = new();

    private ScriptedModelServer(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>A scripted turn: a tool call, or a text. A text with <see cref="Tokens"/> streams each token as a chunk of its own, <see cref="Delay"/>
    /// apart, and records when each was written (T12.5, STU-PERF-5).</summary>
    public sealed record Turn(string? Text, string? Tool = null, string? Arguments = null)
    {
        /// <summary>The tokens of a streamed text, written one chunk each.</summary>
        public IReadOnlyList<string>? Tokens { get; init; }

        /// <summary>The pause before each token after the first.</summary>
        public TimeSpan Delay { get; init; }
    }

    /// <summary>Answers each request by its body instead of the script's queue, for runs that go on at once (T12.5's suites): what a request
    /// needs depends on its own conversation, not on the order requests arrive in.</summary>
    public Func<JsonNode, Turn>? Responder { get; set; }

    /// <summary>When each streamed token was written, by the token's text (<see cref="Stopwatch"/> timestamps of this process).</summary>
    public ConcurrentDictionary<string, long> Emitted { get; } = new(StringComparer.Ordinal);

    /// <summary>When each chat request arrived, by the text of its last user message (<see cref="Stopwatch"/> timestamps of this process).</summary>
    public ConcurrentDictionary<string, long> Arrived { get; } = new(StringComparer.Ordinal);

    /// <summary>The text of a request's last user message.</summary>
    public static string LastUserText(JsonNode body) =>
        body["messages"]?.AsArray().LastOrDefault(m => m?["role"]?.GetValue<string>() == "user")?["content"] switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            JsonArray parts => string.Concat(parts.Select(p => p?["text"]?.GetValue<string>())),
            _ => string.Empty,
        };

    /// <summary>Whether a request's conversation already holds a tool's result: the turn after a tool call.</summary>
    public static bool HasToolResult(JsonNode body) => body["messages"]?.AsArray().Any(m => m?["role"]?.GetValue<string>() == "tool") == true;

    /// <summary>The address, with <c>/v1/</c> for the gateway and <c>/orders/</c> for the tools.</summary>
    public Uri Address { get; }

    /// <summary>The bodies of the chat requests, in order.</summary>
    public ConcurrentQueue<JsonNode> Requests { get; } = new();

    /// <summary>The order identifiers cancelled.</summary>
    public ConcurrentQueue<string> Cancelled { get; } = new();

    /// <summary>The Authorization header of each cancellation, in order: what a tool's credential placed.</summary>
    public ConcurrentQueue<string> CancelAuthorizations { get; } = new();

    /// <summary>The order identifiers looked up.</summary>
    public ConcurrentQueue<string> Lookups { get; } = new();

    /// <summary>The Authorization header of each lookup, in order.</summary>
    public ConcurrentQueue<string> LookupAuthorizations { get; } = new();

    /// <summary>Adds turns to the script.</summary>
    public ScriptedModelServer Then(params Turn[] turns)
    {
        foreach (var turn in turns)
        {
            _turns.Enqueue(turn);
        }

        return this;
    }

    /// <summary>Starts the server on a free loopback port; with <paramref name="forContainers"/>, on every interface, at the address containers on this
    /// machine reach it by (<c>host.docker.internal</c>), for the deployment tier (T12.4).</summary>
    public static async Task<ScriptedModelServer> StartAsync(bool forContainers = false)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(forContainers ? $"http://0.0.0.0:{port}" : $"http://127.0.0.1:{port}");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var server = new ScriptedModelServer(app, new Uri(forContainers ? $"http://host.docker.internal:{port}/" : $"http://127.0.0.1:{port}/"));
        app.MapPost("/v1/chat/completions", server.ChatAsync);
        app.MapPost("/orders/{id}/cancel", (string id, HttpContext http) =>
        {
            server.CancelAuthorizations.Enqueue(http.Request.Headers.Authorization.ToString());
            server.Cancelled.Enqueue(id);
            return Results.Json(new { id, status = "cancelled" });
        });
        app.MapGet("/orders/{id}", (string id, HttpContext http) =>
        {
            server.LookupAuthorizations.Enqueue(http.Request.Headers.Authorization.ToString());
            server.Lookups.Enqueue(id);
            return Results.Json(new { id, status = "shipped" });
        });
        await app.StartAsync();
        return server;
    }

    private async Task ChatAsync(HttpContext http)
    {
        var body = (await JsonNode.ParseAsync(http.Request.Body))!;
        Arrived.TryAdd(LastUserText(body), Stopwatch.GetTimestamp());
        Requests.Enqueue(body);
        var model = body["model"]?.GetValue<string>() ?? "gpt-test";
        var turn = Responder is { } responder ? responder(body) : _turns.TryDequeue(out var next) ? next : new Turn("(the script has no more turns)");
        var id = "chatcmpl-" + Guid.NewGuid().ToString("N")[..12];
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var usage = new JsonObject { ["prompt_tokens"] = 40, ["completion_tokens"] = 12, ["total_tokens"] = 52 };
        if (body["stream"]?.GetValue<bool>() == true)
        {
            http.Response.ContentType = "text/event-stream";
            async Task Send(JsonNode chunk)
            {
                await http.Response.WriteAsync("data: " + chunk.ToJsonString() + "\n\n");
                await http.Response.Body.FlushAsync();
            }

            JsonObject Chunk(JsonObject delta, string? finish) => new()
            {
                ["id"] = id,
                ["object"] = "chat.completion.chunk",
                ["created"] = created,
                ["model"] = model,
                ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }),
            };

            if (turn.Tool is { } tool)
            {
                await Send(Chunk(new JsonObject
                {
                    ["role"] = "assistant",
                    ["tool_calls"] = new JsonArray(new JsonObject
                    {
                        ["index"] = 0,
                        ["id"] = "call_" + id[^8..],
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = turn.Arguments ?? "{}" },
                    }),
                }, null));
                await Send(Chunk([], "tool_calls"));
            }
            else if (turn.Tokens is { Count: > 0 } tokens)
            {
                for (var i = 0; i < tokens.Count; i++)
                {
                    if (i > 0 && turn.Delay > TimeSpan.Zero)
                    {
                        await Task.Delay(turn.Delay);
                    }

                    var delta = new JsonObject { ["content"] = tokens[i] };
                    if (i == 0)
                    {
                        delta["role"] = "assistant";
                    }

                    Emitted.TryAdd(tokens[i].Trim(), Stopwatch.GetTimestamp());
                    await Send(Chunk(delta, null));
                }

                await Send(Chunk([], "stop"));
            }
            else
            {
                await Send(Chunk(new JsonObject { ["role"] = "assistant", ["content"] = turn.Text }, null));
                await Send(Chunk([], "stop"));
            }

            var last = Chunk([], null);
            last["choices"] = new JsonArray();
            last["usage"] = usage;
            await Send(last);
            await http.Response.WriteAsync("data: [DONE]\n\n");
            return;
        }

        var message = new JsonObject { ["role"] = "assistant", ["content"] = turn.Tool is null ? turn.Text ?? string.Concat(turn.Tokens ?? []) : null };
        if (turn.Tool is { } called)
        {
            message["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call_" + id[^8..],
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = called, ["arguments"] = turn.Arguments ?? "{}" },
            });
        }

        await http.Response.WriteAsJsonAsync(new JsonObject
        {
            ["id"] = id,
            ["object"] = "chat.completion",
            ["created"] = created,
            ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = turn.Tool is null ? "stop" : "tool_calls" }),
            ["usage"] = usage,
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

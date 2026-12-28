using System.Collections.Concurrent;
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

    /// <summary>A scripted turn: a tool call, or a text.</summary>
    public sealed record Turn(string? Text, string? Tool = null, string? Arguments = null);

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
        app.MapGet("/orders/{id}", (string id) =>
        {
            server.Lookups.Enqueue(id);
            return Results.Json(new { id, status = "shipped" });
        });
        await app.StartAsync();
        return server;
    }

    private async Task ChatAsync(HttpContext http)
    {
        var body = (await JsonNode.ParseAsync(http.Request.Body))!;
        Requests.Enqueue(body);
        var model = body["model"]?.GetValue<string>() ?? "gpt-test";
        var turn = _turns.TryDequeue(out var next) ? next : new Turn("(the script has no more turns)");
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

        var message = new JsonObject { ["role"] = "assistant", ["content"] = turn.Tool is null ? turn.Text : null };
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

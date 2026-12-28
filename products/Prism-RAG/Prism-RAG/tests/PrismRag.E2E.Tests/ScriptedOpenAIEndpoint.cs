using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Evaluation;
using PrismRag.Testing.Models;

namespace PrismRag.E2E.Tests;

/// <summary>
/// An OpenAI-compatible endpoint on this machine for a deployment under test to reach as its model provider: it lists
/// a chat model and an embedding model, embeds with the hash embeddings of the test toolkit, and answers with the
/// extractive model of the evaluation harness, streamed or not. A container reaches it at <c>host.docker.internal</c>.
/// </summary>
public sealed class ScriptedOpenAIEndpoint : IAsyncDisposable
{
    public const string ChatModel = "scripted-chat";

    public const string EmbeddingModel = "scripted-embed";

    private readonly WebApplication _app;

    private ScriptedOpenAIEndpoint(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    /// <summary>The port it listens on.</summary>
    public int Port { get; }

    /// <summary>How many chat requests it answered.</summary>
    public int ChatRequests => _chats;

    private int _chats;

    public static async Task<ScriptedOpenAIEndpoint> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        // On Linux a container reaches the machine through the bridge, so the endpoint listens on every address; Docker
        // Desktop passes host.docker.internal to the machine's loopback, so elsewhere it listens there only.
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? IPAddress.Any : IPAddress.Loopback, 0));
        var app = builder.Build();
        var embeddings = new HashEmbeddingGenerator();
        ScriptedOpenAIEndpoint? endpoint = null;
        app.MapGet("/v1/models", () => Results.Json(new
        {
            @object = "list",
            // Only the chat model: the embedding model and the width of its vectors, which a listing does not give, are in the gateway's catalogue settings (ComposeFixture.ModelVariables).
            data = new[] { ChatModel }.Select(id => new { id, @object = "model", created = 0, owned_by = "tests" }),
        }));
        app.MapPost("/v1/embeddings", async (HttpContext context) =>
        {
            var request = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var input = request?["input"];
            var texts = input is JsonArray array ? array.Select(item => item?.GetValue<string>() ?? string.Empty).ToList() : [input?.GetValue<string>() ?? string.Empty];
            var base64 = request?["encoding_format"]?.GetValue<string>() == "base64";
            var data = texts.Select((text, index) =>
            {
                var vector = embeddings.Embed(text);
                object embedding = base64 ? Convert.ToBase64String(MemoryMarshal.AsBytes(vector.AsSpan())) : vector;
                return new { @object = "embedding", index, embedding };
            });
            return Results.Json(new { @object = "list", data, model = EmbeddingModel, usage = new { prompt_tokens = texts.Sum(text => text.Length / 4), total_tokens = texts.Sum(text => text.Length / 4) } });
        });
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            Interlocked.Increment(ref endpoint!._chats);
            var request = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var messages = request?["messages"]?.AsArray() ?? [];
            var lastUser = messages.Select((message, index) => (message, index)).LastOrDefault(item => item.message?["role"]?.GetValue<string>() == "user");
            var question = lastUser.message is null ? string.Empty : Text(lastUser.message["content"]);
            var instructions = string.Join("\n", messages.Where((_, index) => index != lastUser.index).Select(message => Text(message?["content"])));
            var answer = ExtractiveChatClient.Answer(instructions, question);
            var usage = new { prompt_tokens = instructions.Length / 4, completion_tokens = answer.Length / 4, total_tokens = (instructions.Length + answer.Length) / 4 };
            if (request?["stream"]?.GetValue<bool>() != true)
            {
                await context.Response.WriteAsJsonAsync(new
                {
                    id = "chatcmpl-scripted",
                    @object = "chat.completion",
                    created = 0,
                    model = ChatModel,
                    choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } },
                    usage,
                });
                return;
            }

            context.Response.ContentType = "text/event-stream";
            async Task WriteAsync(object chunk) =>
                await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", Encoding.UTF8, context.RequestAborted);
            await WriteAsync(new { id = "chatcmpl-scripted", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = new[] { new { index = 0, delta = new { role = "assistant", content = answer }, finish_reason = (string?)null } } });
            await WriteAsync(new { id = "chatcmpl-scripted", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } });
            if (request?["stream_options"]?["include_usage"]?.GetValue<bool>() == true)
            {
                await WriteAsync(new { id = "chatcmpl-scripted", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = Array.Empty<object>(), usage });
            }

            await context.Response.WriteAsync("data: [DONE]\n\n", Encoding.UTF8, context.RequestAborted);
        });
        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        endpoint = new ScriptedOpenAIEndpoint(app, new Uri(address.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("0.0.0.0", "localhost", StringComparison.Ordinal)).Port);
        return endpoint;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    // A message's content: its text, or the text parts of a list of parts.
    private static string Text(JsonNode? content) => content switch
    {
        JsonValue value => value.GetValue<string>(),
        JsonArray parts => string.Concat(parts.Select(part => part?["text"]?.GetValue<string>() ?? string.Empty)),
        _ => string.Empty,
    };
}

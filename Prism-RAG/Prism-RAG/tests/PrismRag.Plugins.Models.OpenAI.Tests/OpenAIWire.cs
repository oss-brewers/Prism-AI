using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Models.OpenAI.Tests;

/// <summary>
/// The OpenAI wire protocol over the scripted server: chat completions, streamed as server-sent events with a final
/// usage chunk, embeddings in base64 or as numbers, the model listing, and the API's error bodies. The compatible
/// plugin's tests use it too, with reasoning sent inline between tags.
/// </summary>
public sealed class OpenAIWire(ProviderHttpScript server, string pathPrefix = "/v1", string? reasoningTag = null) : IChatWire, IEmbeddingWire
{
    private string ChatPath => pathPrefix + "/chat/completions";

    private string EmbeddingsPath => pathPrefix + "/embeddings";

    /// <summary>The path of the model listing.</summary>
    public string Models => pathPrefix + "/models";

    IReadOnlyList<WireChatRequest> IChatWire.Requests => [.. server.Requests.Where(request => request.Path == ChatPath).Select(request => ParseChat(request.Body))];

    IReadOnlyList<WireEmbeddingRequest> IEmbeddingWire.Requests => [.. server.Requests.Where(request => request.Path == EmbeddingsPath).Select(request => ParseEmbedding(request.Body))];

    /// <summary>The raw requests the server received.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Received => server.Requests;

    public void Reset() => server.Reset();

    public void Text(string text, int inputTokens, int outputTokens) =>
        server.Enqueue(ChatPath, Json(Completion(new JsonObject { ["role"] = "assistant", ["content"] = text }, "stop", inputTokens, outputTokens)));

    public void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var events = new List<string>();
        for (var index = 0; index < chunks.Count; index++)
        {
            var delta = new JsonObject { ["content"] = chunks[index] };
            if (index == 0)
            {
                delta["role"] = "assistant";
            }

            events.Add(Chunk(delta, null).ToJsonString());
        }

        events.Add(Chunk(new JsonObject(), "stop").ToJsonString());
        events.Add(new JsonObject { ["id"] = "chatcmpl-1", ["object"] = "chat.completion.chunk", ["created"] = 1700000000, ["model"] = "m", ["choices"] = new JsonArray(), ["usage"] = Usage(inputTokens, outputTokens) }.ToJsonString());
        events.Add("[DONE]");
        server.Enqueue(ChatPath, new ScriptedHttpResponse(200, ProviderHttpScript.EventStream(events), "text/event-stream"));
    }

    public void ToolCall(string callId, string name, string argumentsJson)
    {
        var call = new JsonObject { ["id"] = callId, ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["arguments"] = argumentsJson } };
        server.Enqueue(ChatPath, Json(Completion(new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = new JsonArray(call) }, "tool_calls", 20, 8)));
    }

    public void Reasoning(string reasoning, string answer)
    {
        if (reasoningTag is null)
        {
            throw new NotSupportedException("The OpenAI chat completions API sends no reasoning text.");
        }

        Text($"<{reasoningTag}>{reasoning}</{reasoningTag}>{answer}", 10, 10);
    }

    public void Error(int status, TimeSpan? retryAfter = null)
    {
        var body = new JsonObject { ["error"] = new JsonObject { ["message"] = $"Scripted failure {status}.", ["type"] = "scripted", ["code"] = status.ToString(CultureInfo.InvariantCulture) } }.ToJsonString();
        var response = new ScriptedHttpResponse(status, body);
        if (retryAfter is { } wait)
        {
            response = response with { Headers = new Dictionary<string, string> { ["Retry-After"] = wait.TotalSeconds.ToString(CultureInfo.InvariantCulture) } };
        }

        server.Enqueue(ChatPath, response);
        server.Enqueue(EmbeddingsPath, response);
    }

    public void Slow(TimeSpan delay) =>
        server.Enqueue(ChatPath, Json(Completion(new JsonObject { ["role"] = "assistant", ["content"] = "Late." }, "stop", 1, 1)) with { Delay = delay });

    public void MalformedStream() =>
        server.Enqueue(ChatPath, new ScriptedHttpResponse(200, "data: {\"id\":\"x\",\"choices\":[{\"delta\":{\"content\":\"ok\"\n\ndata: {not json at all\n\n", "text/event-stream"));

    public void Embeddings(int count, int dimensions, int inputTokens) =>
        server.Enqueue(EmbeddingsPath, new ScriptedHttpResponse(200, EmbeddingBody(count, dimensions, inputTokens, base64: true)));

    /// <summary>Answers the listing with the model names given.</summary>
    public void ModelList(params string[] names)
    {
        var data = new JsonArray([.. names.Select(name => (JsonNode)new JsonObject { ["id"] = name, ["object"] = "model", ["created"] = 1700000000, ["owned_by"] = "scripted" })]);
        server.Enqueue(Models, Json(new JsonObject { ["object"] = "list", ["data"] = data }));
    }

    /// <summary>Answers the listing with an error status.</summary>
    public void ModelListError(int status) =>
        server.Enqueue(Models, new ScriptedHttpResponse(status, new JsonObject { ["error"] = new JsonObject { ["message"] = "Scripted failure." } }.ToJsonString()));

    /// <summary>Queues a raw answer for a path under the prefix, such as <c>/audio/speech</c>.</summary>
    public void Raw(string path, ScriptedHttpResponse response) => server.Enqueue(pathPrefix + path, response);

    private static ScriptedHttpResponse Json(JsonObject body) => new(200, body.ToJsonString());

    private static JsonObject Usage(int input, int output) => new() { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output };

    private static JsonObject Completion(JsonObject message, string finish, int input, int output) => new()
    {
        ["id"] = "chatcmpl-1",
        ["object"] = "chat.completion",
        ["created"] = 1700000000,
        ["model"] = "m",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = finish }),
        ["usage"] = Usage(input, output),
    };

    private static JsonObject Chunk(JsonObject delta, string? finish) => new()
    {
        ["id"] = "chatcmpl-1",
        ["object"] = "chat.completion.chunk",
        ["created"] = 1700000000,
        ["model"] = "m",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }),
    };

    // The vectors are listed last first, each marked with its input's position, whose value is also the vector's first.
    // The format follows the request's encoding: the SDK asks for base64 unless told otherwise, so the body is made when
    // the request arrives.
    private static string EmbeddingBody(int count, int dimensions, int inputTokens, bool? base64)
    {
        var data = new JsonArray();
        for (var index = count - 1; index >= 0; index--)
        {
            var values = Enumerable.Range(0, dimensions).Select(position => position == 0 ? index : 0.5f).ToArray();
            JsonNode embedding = base64 == false
                ? new JsonArray([.. values.Select(value => (JsonNode)JsonValue.Create(value))])
                : JsonValue.Create(Convert.ToBase64String(values.SelectMany(BitConverter.GetBytes).ToArray()));
            data.Add(new JsonObject { ["object"] = "embedding", ["index"] = index, ["embedding"] = embedding });
        }

        return new JsonObject { ["object"] = "list", ["data"] = data, ["model"] = "m", ["usage"] = new JsonObject { ["prompt_tokens"] = inputTokens, ["total_tokens"] = inputTokens } }.ToJsonString();
    }

    private static WireChatRequest ParseChat(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var messages = new List<WireMessage>();
        var image = false;
        foreach (var message in root.GetProperty("messages").EnumerateArray())
        {
            var role = message.GetProperty("role").GetString()!;
            var text = string.Empty;
            if (message.TryGetProperty("content", out var content))
            {
                if (content.ValueKind == JsonValueKind.String)
                {
                    text = content.GetString()!;
                }
                else if (content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in content.EnumerateArray())
                    {
                        var type = part.GetProperty("type").GetString();
                        if (type == "text")
                        {
                            text += part.GetProperty("text").GetString();
                        }
                        else if (type == "image_url")
                        {
                            image = true;
                        }
                    }
                }
            }

            messages.Add(new WireMessage(role, text));
        }

        double? Number(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        var maxTokens = Number("max_completion_tokens") ?? Number("max_tokens");
        var tools = root.TryGetProperty("tools", out var declared) ? declared.EnumerateArray().Select(tool => tool.GetProperty("function").GetProperty("name").GetString()!).ToList() : [];
        var stream = root.TryGetProperty("stream", out var streaming) && streaming.ValueKind == JsonValueKind.True;
        var format = root.TryGetProperty("response_format", out var responseFormat) ? responseFormat.GetProperty("type").GetString() : null;
        return new WireChatRequest(messages, Number("temperature"), Number("top_p"), maxTokens is { } max ? (int)max : null, tools, stream, format, image);
    }

    private static WireEmbeddingRequest ParseEmbedding(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var input = root.GetProperty("input");
        IReadOnlyList<string> inputs = input.ValueKind == JsonValueKind.Array ? [.. input.EnumerateArray().Select(item => item.GetString()!)] : [input.GetString()!];
        int? dimensions = root.TryGetProperty("dimensions", out var width) ? width.GetInt32() : null;
        return new WireEmbeddingRequest(inputs, dimensions);
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Models.Ollama.Tests;

/// <summary>
/// Ollama's own API over the scripted server: <c>/api/chat</c>, streamed as one JSON object a line with the counts on
/// the last, <c>/api/embed</c>, the local model list at <c>/api/tags</c>, a model's description at <c>/api/show</c>, and
/// the server's error bodies.
/// </summary>
public sealed class OllamaWire(ProviderHttpScript server) : IChatWire, IEmbeddingWire
{
    private const string ChatPath = "/api/chat";
    private const string EmbedPath = "/api/embed";

    IReadOnlyList<WireChatRequest> IChatWire.Requests => [.. server.Requests.Where(request => request.Path == ChatPath).Select(request => ParseChat(request.Body))];

    IReadOnlyList<WireEmbeddingRequest> IEmbeddingWire.Requests => [.. server.Requests.Where(request => request.Path == EmbedPath).Select(request => ParseEmbedding(request.Body))];

    /// <summary>The raw requests the server received.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Received => server.Requests;

    public void Reset() => server.Reset();

    // A request may ask for one answer or a stream; the server answers a line of JSON either way, and a stream is
    // several lines. The client reads both.
    public void Text(string text, int inputTokens, int outputTokens) =>
        server.Enqueue(ChatPath, Lines(Final(new JsonObject { ["role"] = "assistant", ["content"] = text }, inputTokens, outputTokens)));

    public void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var lines = chunks.Select(chunk => new JsonObject
        {
            ["model"] = "m",
            ["created_at"] = "2026-11-27T00:00:00Z",
            ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = chunk },
            ["done"] = false,
        }).ToList();
        lines.Add(Final(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }, inputTokens, outputTokens));
        server.Enqueue(ChatPath, Lines([.. lines]));
    }

    public void ToolCall(string callId, string name, string argumentsJson)
    {
        var call = new JsonObject { ["function"] = new JsonObject { ["name"] = name, ["arguments"] = JsonNode.Parse(argumentsJson) } };
        server.Enqueue(ChatPath, Lines(Final(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty, ["tool_calls"] = new JsonArray(call) }, 20, 8)));
    }

    public void Reasoning(string reasoning, string answer) =>
        server.Enqueue(ChatPath, Lines(Final(new JsonObject { ["role"] = "assistant", ["content"] = answer, ["thinking"] = reasoning }, 10, 10)));

    public void Error(int status, TimeSpan? retryAfter = null)
    {
        var response = new ScriptedHttpResponse(status, new JsonObject { ["error"] = $"Scripted failure {status}." }.ToJsonString());
        if (retryAfter is { } wait)
        {
            response = response with { Headers = new Dictionary<string, string> { ["Retry-After"] = wait.TotalSeconds.ToString(CultureInfo.InvariantCulture) } };
        }

        server.Enqueue(ChatPath, response);
        server.Enqueue(EmbedPath, response);
    }

    public void Slow(TimeSpan delay) =>
        server.Enqueue(ChatPath, Lines(Final(new JsonObject { ["role"] = "assistant", ["content"] = "Late." }, 1, 1)) with { Delay = delay });

    public void MalformedStream() =>
        server.Enqueue(ChatPath, new ScriptedHttpResponse(200, "{\"model\":\"m\",\"message\":{\"role\":\"assistant\",\"content\":\"ok\"},\"done\":false}\n{not json at all\n", "application/x-ndjson"));

    // Ollama lists the vectors in the order of the inputs; it marks no position.
    public void Embeddings(int count, int dimensions, int inputTokens)
    {
        var vectors = new JsonArray();
        for (var index = 0; index < count; index++)
        {
            vectors.Add(new JsonArray([.. Enumerable.Range(0, dimensions).Select(position => (JsonNode)JsonValue.Create(position == 0 ? index : 0.5f))]));
        }

        server.Enqueue(EmbedPath, new ScriptedHttpResponse(200, new JsonObject { ["model"] = "m", ["embeddings"] = vectors, ["prompt_eval_count"] = inputTokens }.ToJsonString()));
    }

    /// <summary>Answers the model list, and each model's description, with the capabilities and architecture given.</summary>
    public void Models(params (string Name, string[] Capabilities, int? Context, int? Width)[] models)
    {
        ArgumentNullException.ThrowIfNull(models);
        var list = new JsonArray([.. models.Select(model => (JsonNode)new JsonObject
        {
            ["name"] = model.Name,
            ["model"] = model.Name,
            ["modified_at"] = "2026-11-27T00:00:00Z",
            ["size"] = 1000,
            ["digest"] = "sha256:0",
            ["details"] = new JsonObject { ["format"] = "gguf", ["family"] = "llama" },
        })]);
        server.Enqueue("/api/tags", new ScriptedHttpResponse(200, new JsonObject { ["models"] = list }.ToJsonString()));
        foreach (var model in models)
        {
            var info = new JsonObject { ["general.architecture"] = "llama" };
            if (model.Context is { } context)
            {
                info["llama.context_length"] = context;
            }

            if (model.Width is { } width)
            {
                info["llama.embedding_length"] = width;
            }

            var shown = new JsonObject { ["modelfile"] = string.Empty, ["details"] = new JsonObject { ["family"] = "llama" }, ["model_info"] = info };
            if (model.Capabilities.Length > 0)
            {
                shown["capabilities"] = new JsonArray([.. model.Capabilities.Select(capability => (JsonNode)JsonValue.Create(capability))]);
            }

            server.Enqueue("/api/show", new ScriptedHttpResponse(200, shown.ToJsonString()));
        }
    }

    /// <summary>Answers the version probe.</summary>
    public void Version() => server.Enqueue("/api/version", new ScriptedHttpResponse(200, """{"version":"0.12.0"}"""));

    private static JsonObject Final(JsonObject message, int input, int output) => new()
    {
        ["model"] = "m",
        ["created_at"] = "2026-11-27T00:00:00Z",
        ["message"] = message,
        ["done"] = true,
        ["done_reason"] = "stop",
        ["prompt_eval_count"] = input,
        ["eval_count"] = output,
    };

    private static ScriptedHttpResponse Lines(params JsonObject[] lines) =>
        new(200, string.Concat(lines.Select(line => line.ToJsonString() + "\n")), "application/x-ndjson");

    private static WireChatRequest ParseChat(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var messages = new List<WireMessage>();
        var image = false;
        foreach (var message in root.GetProperty("messages").EnumerateArray())
        {
            image |= message.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Array && images.GetArrayLength() > 0;
            messages.Add(new WireMessage(message.GetProperty("role").GetString()!, message.TryGetProperty("content", out var content) ? content.GetString() ?? string.Empty : string.Empty));
        }

        var options = root.TryGetProperty("options", out var declared) && declared.ValueKind == JsonValueKind.Object ? declared : default;
        double? Option(string name) => options.ValueKind == JsonValueKind.Object && options.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        var tools = root.TryGetProperty("tools", out var offered) && offered.ValueKind == JsonValueKind.Array ? offered.EnumerateArray().Select(tool => tool.GetProperty("function").GetProperty("name").GetString()!).ToList() : [];
        var stream = !root.TryGetProperty("stream", out var streaming) || streaming.ValueKind == JsonValueKind.True;
        string? format = root.TryGetProperty("format", out var asked) ? asked.ValueKind == JsonValueKind.Object ? "json_schema" : asked.GetString() : null;
        return new WireChatRequest(messages, Option("temperature"), Option("top_p"), Option("num_predict") is { } max ? (int)max : null, tools, stream, format, image);
    }

    private static WireEmbeddingRequest ParseEmbedding(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var input = root.GetProperty("input");
        IReadOnlyList<string> inputs = input.ValueKind == JsonValueKind.Array ? [.. input.EnumerateArray().Select(item => item.GetString()!)] : [input.GetString()!];
        int? dimensions = root.TryGetProperty("dimensions", out var width) && width.ValueKind == JsonValueKind.Number ? width.GetInt32() : null;
        return new WireEmbeddingRequest(inputs, dimensions);
    }
}

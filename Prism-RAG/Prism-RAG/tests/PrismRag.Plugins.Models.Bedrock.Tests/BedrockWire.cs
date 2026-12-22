using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Models.Bedrock.Tests;

/// <summary>
/// The Bedrock runtime over the scripted server: the Converse API, its stream in AWS event-stream frames, reasoning
/// blocks and tool use, the embedding models' invoke API (one text a request), and the service's error answers.
/// </summary>
public sealed class BedrockWire(ProviderHttpScript server, string chatModel = "scripted-chat", string embeddingModel = "scripted-embed") : IChatWire, IEmbeddingWire
{
    private string Converse => $"/model/{chatModel}/converse";

    private string ConverseStream => $"/model/{chatModel}/converse-stream";

    private string Invoke => $"/model/{embeddingModel}/invoke";

    IReadOnlyList<WireChatRequest> IChatWire.Requests => [.. server.Requests.Where(request => request.Path == Converse || request.Path == ConverseStream).Select(request => ParseChat(request.Body, request.Path == ConverseStream))];

    // An embedding model takes one text a request: the requests of one call are reported as the one request they make up.
    IReadOnlyList<WireEmbeddingRequest> IEmbeddingWire.Requests
    {
        get
        {
            var requests = server.Requests.Where(request => request.Path == Invoke).Select(request => JsonNode.Parse(request.Body)!).ToList();
            return requests.Count == 0
                ? []
                : [new WireEmbeddingRequest([.. requests.Select(request => request["inputText"]!.GetValue<string>())], requests[0]["dimensions"]?.GetValue<int>())];
        }
    }

    /// <summary>The raw requests the server received.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Received => server.Requests;

    public void Reset() => server.Reset();

    // A client that wants an answer to a schema forces a tool of its own carrying the schema; the model answers by
    // calling it, with the JSON as the tool's input.
    public void Text(string text, int inputTokens, int outputTokens) =>
        server.Enqueue(Converse, new ScriptedHttpResponse(200, string.Empty)
        {
            Reply = body => JsonNode.Parse(body)?["toolConfig"]?["toolChoice"]?["tool"]?["name"]?.GetValue<string>() is { } forced
                ? new ScriptedHttpResponse(200, Output([new JsonObject { ["toolUse"] = new JsonObject { ["toolUseId"] = "format_1", ["name"] = forced, ["input"] = JsonNode.Parse(text) } }], "tool_use", inputTokens, outputTokens).ToJsonString())
                : new ScriptedHttpResponse(200, Output([new JsonObject { ["text"] = text }], "end_turn", inputTokens, outputTokens).ToJsonString()),
        });

    public void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var frames = new List<byte>();
        frames.AddRange(Frame("messageStart", new JsonObject { ["role"] = "assistant" }));
        foreach (var chunk in chunks)
        {
            frames.AddRange(Frame("contentBlockDelta", new JsonObject { ["contentBlockIndex"] = 0, ["delta"] = new JsonObject { ["text"] = chunk } }));
        }

        frames.AddRange(Frame("contentBlockStop", new JsonObject { ["contentBlockIndex"] = 0 }));
        frames.AddRange(Frame("messageStop", new JsonObject { ["stopReason"] = "end_turn" }));
        frames.AddRange(Frame("metadata", new JsonObject { ["usage"] = Usage(inputTokens, outputTokens), ["metrics"] = new JsonObject { ["latencyMs"] = 5 } }));
        server.Enqueue(ConverseStream, new ScriptedHttpResponse(200, string.Empty, "application/vnd.amazon.eventstream") { BodyBytes = frames });
    }

    public void ToolCall(string callId, string name, string argumentsJson) =>
        Answer(Converse, Output([new JsonObject { ["toolUse"] = new JsonObject { ["toolUseId"] = callId, ["name"] = name, ["input"] = JsonNode.Parse(argumentsJson) } }], "tool_use", 20, 8));

    public void Reasoning(string reasoning, string answer) =>
        Answer(Converse, Output(
            [
                new JsonObject { ["reasoningContent"] = new JsonObject { ["reasoningText"] = new JsonObject { ["text"] = reasoning, ["signature"] = "scripted-signature" } } },
                new JsonObject { ["text"] = answer },
            ],
            "end_turn",
            10,
            10));

    public void Error(int status, TimeSpan? retryAfter = null)
    {
        var type = status switch { 401 or 403 => "AccessDeniedException", 429 => "ThrottlingException", 503 => "ServiceUnavailableException", >= 500 => "InternalServerException", _ => "ValidationException" };
        var headers = new Dictionary<string, string> { ["x-amzn-ErrorType"] = type };
        if (retryAfter is { } wait)
        {
            headers["Retry-After"] = wait.TotalSeconds.ToString(CultureInfo.InvariantCulture);
        }

        var response = new ScriptedHttpResponse(status, new JsonObject { ["message"] = $"Scripted failure {status}." }.ToJsonString()) { Headers = headers };
        server.Enqueue(Converse, response);
        server.Enqueue(ConverseStream, response);
        server.Enqueue(Invoke, response);
    }

    public void Slow(TimeSpan delay) =>
        server.Enqueue(Converse, new ScriptedHttpResponse(200, Output([new JsonObject { ["text"] = "Late." }], "end_turn", 1, 1).ToJsonString()) with { Delay = delay });

    public void MalformedStream()
    {
        var frame = Frame("contentBlockDelta", new JsonObject { ["contentBlockIndex"] = 0, ["delta"] = new JsonObject { ["text"] = "ok" } });
        frame[^1] ^= 0xFF;
        server.Enqueue(ConverseStream, new ScriptedHttpResponse(200, string.Empty, "application/vnd.amazon.eventstream") { BodyBytes = [.. Frame("messageStart", new JsonObject { ["role"] = "assistant" }), .. frame] });
    }

    public void Embeddings(int count, int dimensions, int inputTokens)
    {
        for (var index = 0; index < count; index++)
        {
            var vector = new JsonArray([.. Enumerable.Range(0, dimensions).Select(position => (JsonNode)JsonValue.Create(position == 0 ? index : 0.5f))]);
            var tokens = (inputTokens / count) + (index == 0 ? inputTokens % count : 0);
            Answer(Invoke, new JsonObject { ["embedding"] = vector, ["inputTextTokenCount"] = tokens });
        }
    }

    private void Answer(string path, JsonObject body) => server.Enqueue(path, new ScriptedHttpResponse(200, body.ToJsonString()));

    private static JsonObject Usage(int input, int output) => new() { ["inputTokens"] = input, ["outputTokens"] = output, ["totalTokens"] = input + output };

    private static JsonObject Output(JsonArray content, string stop, int input, int output) => new()
    {
        ["output"] = new JsonObject { ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content } },
        ["stopReason"] = stop,
        ["usage"] = Usage(input, output),
        ["metrics"] = new JsonObject { ["latencyMs"] = 5 },
    };

    /// <summary>One AWS event-stream frame: its lengths, the CRC of its prelude, its string headers, its payload and the CRC of all.</summary>
    public static byte[] Frame(string eventType, JsonObject payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var headers = new List<byte>();
        foreach (var (name, value) in new[] { (":event-type", eventType), (":content-type", "application/json"), (":message-type", "event") })
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            var valueBytes = Encoding.UTF8.GetBytes(value);
            headers.Add((byte)nameBytes.Length);
            headers.AddRange(nameBytes);
            headers.Add(7);
            headers.Add((byte)(valueBytes.Length >> 8));
            headers.Add((byte)valueBytes.Length);
            headers.AddRange(valueBytes);
        }

        var body = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var total = 12 + headers.Count + body.Length + 4;
        var frame = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(0), (uint)total);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)headers.Count);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(8), Crc32(frame.AsSpan(0, 8)));
        headers.CopyTo(frame, 12);
        body.CopyTo(frame, 12 + headers.Count);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(total - 4), Crc32(frame.AsSpan(0, total - 4)));
        return frame;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }

    private static WireChatRequest ParseChat(string body, bool stream)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var messages = new List<WireMessage>();
        var image = false;
        if (root.TryGetProperty("system", out var system))
        {
            messages.Add(new WireMessage("system", TextOf(system, ref image)));
        }

        foreach (var message in root.GetProperty("messages").EnumerateArray())
        {
            var role = message.GetProperty("role").GetString()!;
            var content = message.GetProperty("content");

            // A tool's result goes back in a user message, which the kit knows as the tool's own message.
            if (content.EnumerateArray().Any(block => block.TryGetProperty("toolResult", out _)))
            {
                role = "tool";
            }

            messages.Add(new WireMessage(role, TextOf(content, ref image)));
        }

        var config = root.TryGetProperty("inferenceConfig", out var inference) ? inference : default;
        double? Number(string name) => config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        var tools = new List<string>();
        if (root.TryGetProperty("toolConfig", out var toolConfig) && toolConfig.TryGetProperty("tools", out var declared))
        {
            tools.AddRange(declared.EnumerateArray().Where(tool => tool.TryGetProperty("toolSpec", out _)).Select(tool => tool.GetProperty("toolSpec").GetProperty("name").GetString()!));
        }

        var forced = toolConfig.ValueKind == JsonValueKind.Object && toolConfig.TryGetProperty("toolChoice", out var choice) && choice.TryGetProperty("tool", out _);
        var format = root.TryGetProperty("outputConfig", out _) || forced ? "json_schema" : null;
        return new WireChatRequest(messages, Number("temperature"), Number("topP"), Number("maxTokens") is { } max ? (int)max : null, tools, stream, format, image);
    }

    private static string TextOf(JsonElement blocks, ref bool image)
    {
        var text = new StringBuilder();
        foreach (var block in blocks.EnumerateArray())
        {
            if (block.TryGetProperty("text", out var value))
            {
                text.Append(value.GetString());
            }
            else if (block.TryGetProperty("image", out _))
            {
                image = true;
            }
            else if (block.TryGetProperty("toolResult", out var result))
            {
                text.Append(TextOf(result.GetProperty("content"), ref image));
            }
        }

        return text.ToString();
    }
}

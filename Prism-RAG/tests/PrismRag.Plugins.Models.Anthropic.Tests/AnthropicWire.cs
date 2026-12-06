using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Models.Anthropic.Tests;

/// <summary>
/// The Anthropic Messages API over the scripted server: messages, streamed as named server-sent events, thinking blocks,
/// tool use, the model listing and the API's error bodies.
/// </summary>
public sealed class AnthropicWire(ProviderHttpScript server) : IChatWire
{
    /// <summary>The path of the Messages API.</summary>
    public const string MessagesPath = "/v1/messages";

    /// <summary>The path of the model listing.</summary>
    public const string ModelsPath = "/v1/models";

    IReadOnlyList<WireChatRequest> IChatWire.Requests => [.. server.Requests.Where(request => request.Path == MessagesPath).Select(request => Parse(request.Body))];

    /// <summary>The raw requests the server received.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Received => server.Requests;

    public void Reset() => server.Reset();

    public void Text(string text, int inputTokens, int outputTokens) =>
        Message([new JsonObject { ["type"] = "text", ["text"] = text }], "end_turn", inputTokens, outputTokens);

    public void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var events = new List<(string Name, JsonObject Data)>
        {
            ("message_start", new JsonObject { ["type"] = "message_start", ["message"] = Envelope(new JsonArray(), null, inputTokens, 1) }),
            ("content_block_start", new JsonObject { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = string.Empty } }),
        };
        events.AddRange(chunks.Select(chunk => ("content_block_delta", new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = chunk } })));
        events.Add(("content_block_stop", new JsonObject { ["type"] = "content_block_stop", ["index"] = 0 }));
        events.Add(("message_delta", new JsonObject { ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = "end_turn", ["stop_sequence"] = null }, ["usage"] = new JsonObject { ["output_tokens"] = outputTokens } }));
        events.Add(("message_stop", new JsonObject { ["type"] = "message_stop" }));
        server.Enqueue(MessagesPath, new ScriptedHttpResponse(200, EventStream(events.Select(item => (item.Name, item.Data.ToJsonString()))), "text/event-stream"));
    }

    public void ToolCall(string callId, string name, string argumentsJson) =>
        Message([new JsonObject { ["type"] = "tool_use", ["id"] = callId, ["name"] = name, ["input"] = JsonNode.Parse(argumentsJson) }], "tool_use", 20, 8);

    public void Reasoning(string reasoning, string answer) =>
        Message(
            [
                new JsonObject { ["type"] = "thinking", ["thinking"] = reasoning, ["signature"] = "scripted-signature" },
                new JsonObject { ["type"] = "text", ["text"] = answer },
            ],
            "end_turn",
            10,
            10);

    public void Error(int status, TimeSpan? retryAfter = null)
    {
        var type = status switch { 401 => "authentication_error", 429 => "rate_limit_error", 529 => "overloaded_error", >= 500 => "api_error", _ => "invalid_request_error" };
        var body = new JsonObject { ["type"] = "error", ["error"] = new JsonObject { ["type"] = type, ["message"] = $"Scripted failure {status}." } }.ToJsonString();
        var response = new ScriptedHttpResponse(status, body);
        if (retryAfter is { } wait)
        {
            response = response with { Headers = new Dictionary<string, string> { ["Retry-After"] = wait.TotalSeconds.ToString(CultureInfo.InvariantCulture) } };
        }

        server.Enqueue(MessagesPath, response);
    }

    public void Slow(TimeSpan delay) =>
        server.Enqueue(MessagesPath, new ScriptedHttpResponse(200, Envelope(new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Late." }), "end_turn", 1, 1).ToJsonString()) with { Delay = delay });

    public void MalformedStream() =>
        server.Enqueue(MessagesPath, new ScriptedHttpResponse(200, "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\n\nevent: content_block_delta\ndata: {not json at all\n\n", "text/event-stream"));

    /// <summary>Answers the listing with the models given, the first page saying there is more when asked.</summary>
    public void Models(IEnumerable<JsonObject> models, bool hasMore = false)
    {
        var data = new JsonArray([.. models]);
        var ids = data.Select(model => model!["id"]!.GetValue<string>()).ToList();
        server.Enqueue(ModelsPath, new ScriptedHttpResponse(200, new JsonObject { ["data"] = data, ["has_more"] = hasMore, ["first_id"] = ids.FirstOrDefault(), ["last_id"] = ids.LastOrDefault() }.ToJsonString()));
    }

    /// <summary>A model of the listing.</summary>
    public static JsonObject Model(string id, long? maxInput = null, long? maxOutput = null, bool? images = null, bool? thinking = null)
    {
        var model = new JsonObject { ["type"] = "model", ["id"] = id, ["display_name"] = id, ["created_at"] = "2026-01-01T00:00:00Z" };
        if (maxInput is { } input)
        {
            model["max_input_tokens"] = input;
        }

        if (maxOutput is { } output)
        {
            model["max_tokens"] = output;
        }

        if (images is not null || thinking is not null)
        {
            var supported = (bool value) => new JsonObject { ["supported"] = value };
            model["capabilities"] = new JsonObject
            {
                ["batch"] = supported(true),
                ["citations"] = supported(true),
                ["code_execution"] = supported(false),
                ["image_input"] = supported(images ?? true),
                ["pdf_input"] = supported(true),
                ["structured_outputs"] = supported(true),
                ["thinking"] = new JsonObject { ["supported"] = thinking ?? true, ["types"] = new JsonObject { ["adaptive"] = supported(thinking ?? true), ["enabled"] = supported(thinking ?? true) } },
            };
        }

        return model;
    }

    private void Message(JsonArray content, string stop, int input, int output) =>
        server.Enqueue(MessagesPath, new ScriptedHttpResponse(200, Envelope(content, stop, input, output).ToJsonString()));

    private static JsonObject Envelope(JsonArray content, string? stop, int input, int output) => new()
    {
        ["id"] = "msg_1",
        ["type"] = "message",
        ["role"] = "assistant",
        ["model"] = "m",
        ["content"] = content,
        ["stop_reason"] = stop,
        ["stop_sequence"] = null,
        ["usage"] = new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output },
    };

    private static string EventStream(IEnumerable<(string Name, string Data)> events)
    {
        var body = new StringBuilder();
        foreach (var (name, data) in events)
        {
            body.Append("event: ").Append(name).Append('\n').Append("data: ").Append(data).Append("\n\n");
        }

        return body.ToString();
    }

    private static WireChatRequest Parse(string body)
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
            if (content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(part => part.GetProperty("type").GetString() == "tool_result"))
            {
                role = "tool";
            }

            messages.Add(new WireMessage(role, TextOf(content, ref image)));
        }

        double? Number(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        var tools = root.TryGetProperty("tools", out var declared) ? declared.EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!).ToList() : [];
        var stream = root.TryGetProperty("stream", out var streaming) && streaming.ValueKind == JsonValueKind.True;
        var format = body.Contains("\"json_schema\"", StringComparison.Ordinal) ? "json_schema" : null;
        return new WireChatRequest(messages, Number("temperature"), Number("top_p"), Number("max_tokens") is { } max ? (int)max : null, tools, stream, format, image);
    }

    private static string TextOf(JsonElement content, ref bool image)
    {
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString()!;
        }

        var text = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            switch (part.GetProperty("type").GetString())
            {
                case "text":
                    text.Append(part.GetProperty("text").GetString());
                    break;
                case "image":
                    image = true;
                    break;
                case "tool_result" when part.TryGetProperty("content", out var result):
                    text.Append(TextOf(result, ref image));
                    break;
            }
        }

        return text.ToString();
    }
}

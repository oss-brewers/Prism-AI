using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Conformance;

namespace PrismRag.Plugins.Models.Google.Tests;

/// <summary>
/// The Gemini API over the scripted server: content generation, streamed as server-sent events with the usage in the
/// last chunk, thought parts, function calls, embeddings, the model listing, and error bodies whose retry information
/// says when to try again.
/// </summary>
public sealed class GoogleWire(ProviderHttpScript server, string chatModel = "scripted-chat", string embeddingModel = "scripted-embed") : IChatWire, IEmbeddingWire
{
    /// <summary>The path of the model listing.</summary>
    public const string ModelsPath = "/v1/models";

    private string Generate => $"/v1/models/{chatModel}:generateContent";

    private string StreamGenerate => $"/v1/models/{chatModel}:streamGenerateContent";

    private string Embed => $"/v1/models/{embeddingModel}:batchEmbedContents";

    IReadOnlyList<WireChatRequest> IChatWire.Requests => [.. server.Requests.Where(request => request.Path == Generate || request.Path == StreamGenerate).Select(request => ParseChat(request.Body, request.Path == StreamGenerate))];

    IReadOnlyList<WireEmbeddingRequest> IEmbeddingWire.Requests => [.. server.Requests.Where(request => request.Path.Contains(':', StringComparison.Ordinal) && request.Path.StartsWith($"/v1/models/{embeddingModel}:", StringComparison.Ordinal)).Select(request => ParseEmbedding(request.Body))];

    /// <summary>The raw requests the server received.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Received => server.Requests;

    public void Reset() => server.Reset();

    public void Text(string text, int inputTokens, int outputTokens) =>
        Answer(Generate, Response([new JsonObject { ["text"] = text }], "STOP", inputTokens, outputTokens));

    public void Stream(IReadOnlyList<string> chunks, int inputTokens, int outputTokens)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var events = new List<string>();
        for (var index = 0; index < chunks.Count; index++)
        {
            var last = index == chunks.Count - 1;
            events.Add(Response([new JsonObject { ["text"] = chunks[index] }], last ? "STOP" : null, last ? inputTokens : null, last ? outputTokens : null).ToJsonString());
        }

        server.Enqueue(StreamGenerate, new ScriptedHttpResponse(200, ProviderHttpScript.EventStream(events), "text/event-stream"));
    }

    public void ToolCall(string callId, string name, string argumentsJson) =>
        Answer(Generate, Response([new JsonObject { ["functionCall"] = new JsonObject { ["id"] = callId, ["name"] = name, ["args"] = JsonNode.Parse(argumentsJson) } }], "STOP", 20, 8));

    public void Reasoning(string reasoning, string answer) =>
        Answer(Generate, Response([new JsonObject { ["text"] = reasoning, ["thought"] = true }, new JsonObject { ["text"] = answer }], "STOP", 10, 10));

    public void Error(int status, TimeSpan? retryAfter = null)
    {
        var details = new JsonArray();
        if (retryAfter is { } wait)
        {
            details.Add(new JsonObject { ["@type"] = "type.googleapis.com/google.rpc.RetryInfo", ["retryDelay"] = wait.TotalSeconds.ToString(CultureInfo.InvariantCulture) + "s" });
        }

        var state = status switch { 401 => "UNAUTHENTICATED", 403 => "PERMISSION_DENIED", 429 => "RESOURCE_EXHAUSTED", 503 => "UNAVAILABLE", >= 500 => "INTERNAL", _ => "INVALID_ARGUMENT" };
        var body = new JsonObject { ["error"] = new JsonObject { ["code"] = status, ["message"] = $"Scripted failure {status}.", ["status"] = state, ["details"] = details } }.ToJsonString();
        var response = new ScriptedHttpResponse(status, body);
        server.Enqueue(Generate, response);
        server.Enqueue(StreamGenerate, response);
        server.Enqueue(Embed, response);
    }

    public void Slow(TimeSpan delay) =>
        server.Enqueue(Generate, new ScriptedHttpResponse(200, Response([new JsonObject { ["text"] = "Late." }], "STOP", 1, 1).ToJsonString()) with { Delay = delay });

    public void MalformedStream() =>
        server.Enqueue(StreamGenerate, new ScriptedHttpResponse(200, "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"ok\"\n\ndata: {not json at all\n\n", "text/event-stream"));

    public void Embeddings(int count, int dimensions, int inputTokens)
    {
        var embeddings = new JsonArray();
        for (var index = 0; index < count; index++)
        {
            embeddings.Add(new JsonObject { ["values"] = new JsonArray([.. Enumerable.Range(0, dimensions).Select(position => (JsonNode)JsonValue.Create(position == 0 ? index : 0.5f))]) });
        }

        // The API reports no tokens for embeddings.
        _ = inputTokens;
        Answer(Embed, new JsonObject { ["embeddings"] = embeddings });
    }

    /// <summary>Answers the listing with the models given.</summary>
    public void Models(params JsonObject[] models) =>
        Answer(ModelsPath, new JsonObject { ["models"] = new JsonArray([.. models]) });

    /// <summary>A model of the listing.</summary>
    public static JsonObject Model(string name, string[] actions, int? input = null, int? output = null, bool? thinking = null)
    {
        var model = new JsonObject { ["name"] = "models/" + name, ["displayName"] = name, ["supportedGenerationMethods"] = new JsonArray([.. actions.Select(action => (JsonNode)JsonValue.Create(action))]) };
        if (input is { } inputLimit)
        {
            model["inputTokenLimit"] = inputLimit;
        }

        if (output is { } outputLimit)
        {
            model["outputTokenLimit"] = outputLimit;
        }

        if (thinking is { } thinks)
        {
            model["thinking"] = thinks;
        }

        return model;
    }

    private void Answer(string path, JsonObject body) => server.Enqueue(path, new ScriptedHttpResponse(200, body.ToJsonString()));

    private static JsonObject Response(JsonArray parts, string? finish, int? input, int? output)
    {
        var candidate = new JsonObject { ["content"] = new JsonObject { ["role"] = "model", ["parts"] = parts }, ["index"] = 0 };
        if (finish is not null)
        {
            candidate["finishReason"] = finish;
        }

        var response = new JsonObject { ["candidates"] = new JsonArray(candidate), ["modelVersion"] = "m" };
        if (input is not null || output is not null)
        {
            response["usageMetadata"] = new JsonObject { ["promptTokenCount"] = input ?? 0, ["candidatesTokenCount"] = output ?? 0, ["totalTokenCount"] = (input ?? 0) + (output ?? 0) };
        }

        return response;
    }

    private static WireChatRequest ParseChat(string body, bool stream)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var messages = new List<WireMessage>();
        var image = false;
        if (root.TryGetProperty("systemInstruction", out var system))
        {
            messages.Add(new WireMessage("system", TextOf(system.GetProperty("parts"), ref image)));
        }

        foreach (var content in root.GetProperty("contents").EnumerateArray())
        {
            var role = content.TryGetProperty("role", out var named) ? named.GetString()! : "user";
            var parts = content.GetProperty("parts");

            // A function's result goes back as a part of its own, which the kit knows as the tool's message.
            if (parts.EnumerateArray().Any(part => part.TryGetProperty("functionResponse", out _)))
            {
                role = "tool";
            }

            messages.Add(new WireMessage(role == "model" ? "assistant" : role, TextOf(parts, ref image)));
        }

        var config = root.TryGetProperty("generationConfig", out var generation) ? generation : default;
        double? Number(string name) => config.ValueKind == JsonValueKind.Object && config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
        var tools = new List<string>();
        if (root.TryGetProperty("tools", out var declared))
        {
            foreach (var tool in declared.EnumerateArray())
            {
                if (tool.TryGetProperty("functionDeclarations", out var functions))
                {
                    tools.AddRange(functions.EnumerateArray().Select(function => function.GetProperty("name").GetString()!));
                }
            }
        }

        var format = config.ValueKind == JsonValueKind.Object && (config.TryGetProperty("responseSchema", out _) || config.TryGetProperty("responseJsonSchema", out _)) ? "json_schema" : null;
        return new WireChatRequest(messages, Number("temperature"), Number("topP"), Number("maxOutputTokens") is { } max ? (int)max : null, tools, stream, format, image);
    }

    private static string TextOf(JsonElement parts, ref bool image)
    {
        var text = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var value))
            {
                text.Append(value.GetString());
            }
            else if (part.TryGetProperty("inlineData", out _))
            {
                image = true;
            }
            else if (part.TryGetProperty("functionResponse", out var result))
            {
                text.Append(result.GetProperty("response").GetRawText());
            }
        }

        return text.ToString();
    }

    private static WireEmbeddingRequest ParseEmbedding(string body)
    {
        using var document = JsonDocument.Parse(body);
        var requests = document.RootElement.TryGetProperty("requests", out var batch) ? batch.EnumerateArray().ToList() : [document.RootElement];
        var inputs = new List<string>();
        int? dimensions = null;
        foreach (var request in requests)
        {
            var image = false;
            inputs.Add(TextOf(request.GetProperty("content").GetProperty("parts"), ref image));
            if (request.TryGetProperty("outputDimensionality", out var width))
            {
                dimensions = width.GetInt32();
            }
        }

        return new WireEmbeddingRequest(inputs, dimensions);
    }
}

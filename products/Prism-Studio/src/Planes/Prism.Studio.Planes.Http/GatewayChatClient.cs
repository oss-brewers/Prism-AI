using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace Prism.Studio.Planes.Http;

/// <summary>A chat client of Prism Gateway's <c>POST /v1/chat/completions</c> (L06, section 9): the OpenAI form, as the principal, with the call's
/// feature, lane, run and session in the gateway's headers so that its usage is the caller's. The user is the token's subject; the agent and the
/// resource cannot be named over HTTP. A model call is never tried again by Studio: the gateway retries at its one level.</summary>
public sealed class GatewayChatClient(PlaneTransport transport, Principal by, string model, string feature, ModelTags tags) : IChatClient
{
    /// <inheritdoc />
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var body = Body(messages, options, stream: false);
        var answer = await transport.JsonAsync(by, () => Request(body), PlaneCallKind.Write, null, cancellationToken);
        var choice = answer.Items("choices").FirstOrDefault();
        var message = choice.Prop("message");
        var contents = new List<AIContent>();
        if (message.Str("content") is { Length: > 0 } text)
        {
            contents.Add(new TextContent(text));
        }

        foreach (var call in message.Items("tool_calls"))
        {
            contents.Add(Call(call.Str("id") ?? string.Empty, call.Prop("function").Str("name") ?? string.Empty, call.Prop("function").Str("arguments")));
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            ModelId = answer.Str("model"),
            ResponseId = answer.Str("id"),
            FinishReason = Finish(choice.Str("finish_reason")),
            Usage = Usage(answer.Prop("usage")),
        };
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = Body(messages, options, stream: true);
        using var response = await transport.SendAsync(by, () => Request(body), PlaneCallKind.Stream, null, cancellationToken);
        await transport.EnsureAsync(response, null, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
        ChatFinishReason? finish = null;
        await foreach (var frame in ServerSentEvents.ReadAsync(stream, cancellationToken))
        {
            if (frame.Data == "[DONE]")
            {
                break;
            }

            var chunk = JsonElement.Parse(frame.Data);
            if (chunk.Prop("error") is { ValueKind: JsonValueKind.Object })
            {
                throw ComponentProblems.Translate(transport.Component, 502, frame.Data, null);
            }

            var update = new ChatResponseUpdate { Role = ChatRole.Assistant, ModelId = chunk.Str("model"), ResponseId = chunk.Str("id") };
            foreach (var choice in chunk.Items("choices"))
            {
                var delta = choice.Prop("delta");
                if (delta.Str("content") is { Length: > 0 } text)
                {
                    update.Contents.Add(new TextContent(text));
                }

                foreach (var call in delta.Items("tool_calls"))
                {
                    var index = (int)(call.Long("index") ?? 0);
                    var current = calls.TryGetValue(index, out var known) ? known : (string.Empty, string.Empty, new StringBuilder());
                    current.Item1 = call.Str("id") ?? current.Item1;
                    current.Item2 = call.Prop("function").Str("name") ?? current.Item2;
                    current.Item3.Append(call.Prop("function").Str("arguments"));
                    calls[index] = current;
                }

                if (choice.Str("finish_reason") is { } reason)
                {
                    finish = Finish(reason);
                }
            }

            if (chunk.Prop("usage") is { ValueKind: JsonValueKind.Object } usage)
            {
                update.Contents.Add(new UsageContent(Usage(usage)!));
            }

            if (update.Contents.Count > 0)
            {
                yield return update;
            }
        }

        // A tool call arrives in pieces; it is given whole once the stream has ended.
        var last = new ChatResponseUpdate { Role = ChatRole.Assistant, FinishReason = finish };
        foreach (var (_, call) in calls)
        {
            last.Contents.Add(Call(call.Id, call.Name, call.Arguments.ToString()));
        }

        yield return last;
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("prism-gateway", transport.Options.Address, model)
        : serviceKey is null && serviceType.IsInstanceOfType(this) ? this
        : null;

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private HttpRequestMessage Request(JsonObject body)
    {
        var request = PlaneTransport.Request(HttpMethod.Post, "v1/chat/completions", JsonElement.Parse(body.ToJsonString()));
        request.Headers.TryAddWithoutValidation("X-Prism-Feature", feature);
        request.Headers.TryAddWithoutValidation("X-Prism-Lane", tags.Background ? "background" : "interactive");
        if (tags.RunId is { } run)
        {
            request.Headers.TryAddWithoutValidation("X-Prism-Run-Id", run);
        }

        if (tags.SessionId is { } session)
        {
            request.Headers.TryAddWithoutValidation("X-Prism-Session-Id", session);
        }

        return request;
    }

    internal JsonObject Body(IEnumerable<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray([.. messages.SelectMany(ToWire)]),
            ["stream"] = stream,
        };
        if (options?.Temperature is { } temperature)
        {
            body["temperature"] = temperature;
        }

        if (options?.TopP is { } topP)
        {
            body["top_p"] = topP;
        }

        if (options?.MaxOutputTokens is { } max)
        {
            body["max_completion_tokens"] = max;
        }

        if (options?.Seed is { } seed)
        {
            body["seed"] = seed;
        }

        if (options?.StopSequences is { Count: > 0 } stop)
        {
            body["stop"] = new JsonArray([.. stop.Select(s => (JsonNode)s)]);
        }

        if (options?.Tools is { Count: > 0 } tools)
        {
            body["tools"] = new JsonArray([.. tools.OfType<AIFunctionDeclaration>().Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = JsonNode.Parse(t.JsonSchema.GetRawText()),
                },
            })]);
            if (options.ToolMode is RequiredChatToolMode)
            {
                body["tool_choice"] = "required";
            }
            else if (options.ToolMode is NoneChatToolMode)
            {
                body["tool_choice"] = "none";
            }
        }

        if (options?.ResponseFormat is ChatResponseFormatJson { Schema: { } schema } json)
        {
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject { ["name"] = json.SchemaName ?? "answer", ["schema"] = JsonNode.Parse(schema.GetRawText()) },
            };
        }
        else if (options?.ResponseFormat is ChatResponseFormatJson)
        {
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        return body;
    }

    private static IEnumerable<JsonNode> ToWire(ChatMessage message)
    {
        var role = message.Role == ChatRole.System ? "system" : message.Role == ChatRole.Assistant ? "assistant" : message.Role == ChatRole.Tool ? "tool" : "user";
        var results = message.Contents.OfType<FunctionResultContent>().ToList();
        if (results.Count > 0)
        {
            foreach (var result in results)
            {
                yield return new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = result.CallId,
                    ["content"] = result.Result is string text ? text : JsonSerializer.Serialize(result.Result, AIJsonUtilities.DefaultOptions),
                };
            }

            yield break;
        }

        var node = new JsonObject { ["role"] = role, ["content"] = message.Text };
        var calls = message.Contents.OfType<FunctionCallContent>().ToList();
        if (calls.Count > 0)
        {
            node["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.CallId,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = JsonSerializer.Serialize(c.Arguments, AIJsonUtilities.DefaultOptions) },
            })]);
        }

        yield return node;
    }

    private static FunctionCallContent Call(string id, string name, string? arguments)
    {
        Dictionary<string, object?>? parsed = null;
        if (!string.IsNullOrWhiteSpace(arguments))
        {
            try
            {
                parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(arguments, AIJsonUtilities.DefaultOptions);
            }
            catch (JsonException)
            {
                parsed = new Dictionary<string, object?> { ["arguments"] = arguments };
            }
        }

        return new FunctionCallContent(id, name, parsed);
    }

    private static ChatFinishReason? Finish(string? reason) => reason switch
    {
        null => null,
        "stop" => ChatFinishReason.Stop,
        "length" => ChatFinishReason.Length,
        "tool_calls" => ChatFinishReason.ToolCalls,
        "content_filter" => ChatFinishReason.ContentFilter,
        _ => new ChatFinishReason(reason),
    };

    private static UsageDetails? Usage(JsonElement usage) => usage.ValueKind != JsonValueKind.Object
        ? null
        : new UsageDetails
        {
            InputTokenCount = usage.Long("prompt_tokens"),
            OutputTokenCount = usage.Long("completion_tokens"),
            TotalTokenCount = usage.Long("total_tokens"),
        };

    /// <inheritdoc />
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"prism-gateway {model}");
}

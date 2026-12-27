using PrismRag.Abstractions.Models;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Api.OpenAICompat;

/// <summary>
/// A chat completion of a model of the workspace (<c>model@instance@provider</c>, FR-API-010), passed through the model
/// gateway as it is: the messages with their tool calls and results, the tools, the tool choice and the response format;
/// the answer comes back with its tool calls, for the caller to run. The gateway meters the call under the caller.
/// </summary>
internal static class RawModelCompletionAdapter
{
    /// <summary>The feature the gateway meters these calls under.</summary>
    public const string Feature = "openai.chat";

    public static async Task<IResult> HandleAsync(HttpContext context, JsonElement body, ModelTarget target, IModelResolver models, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(models);
        if (OpenAIJson.Integer(body, "n") is > 1)
        {
            return OpenAIChatRequest.Invalid("A model gives one choice here; n is 1.", "n");
        }

        var (messages, invalid) = RawChatRequest.Messages(body);
        if (invalid is not null)
        {
            return invalid;
        }

        var (options, refused) = RawChatRequest.Options(body);
        if (refused is not null)
        {
            return refused;
        }

        IChatClient client;
        try
        {
            client = await models.GetChatClientAsync(target.Model, new ModelUse(Feature), cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return RawChatRequest.Unresolved(target, failure.Error);
        }

        using (client)
        {
            var created = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var id = "chatcmpl-" + Guid.CreateVersion7().ToString("N", CultureInfo.InvariantCulture);
            if (!OpenAIJson.Flag(body, "stream"))
            {
                ChatResponse response;
                try
                {
                    response = await client.GetResponseAsync(messages!, options, cancellationToken).ConfigureAwait(false);
                }
                catch (PortException failure)
                {
                    return OpenAIErrorWriter.Write(ModelErrors.From(failure));
                }

                return Results.Json(RawChatResponses.Completion(id, created, target.Name, response));
            }

            var includeUsage = body.TryGetProperty("stream_options", out var streamOptions) && OpenAIJson.Flag(streamOptions, "include_usage");
            await RawChatResponses.StreamAsync(context.Response, id, created, target.Name, client.GetStreamingResponseAsync(messages!, options, cancellationToken), includeUsage, cancellationToken).ConfigureAwait(false);
            return Results.Empty;
        }
    }
}

/// <summary>An OpenAI chat request read into the messages and options of <c>Microsoft.Extensions.AI</c>.</summary>
internal static class RawChatRequest
{
    private static readonly JsonElement _emptySchema = JsonElement.Parse("""{"type":"object","properties":{}}""").Clone();

    /// <summary>The messages, or the error that refuses them.</summary>
    public static (List<ChatMessage>? Messages, IResult? Error) Messages(JsonElement body)
    {
        if (OpenAIJson.Array(body, "messages") is not { } given || given.GetArrayLength() == 0)
        {
            return (null, OpenAIChatRequest.Invalid("Give the messages.", "messages"));
        }

        var messages = new List<ChatMessage>();
        foreach (var message in given.EnumerateArray())
        {
            switch (OpenAIJson.Text(message, "role"))
            {
                case "system" or "developer" when OpenAIJson.Content(message) is { } text:
                    messages.Add(new ChatMessage(ChatRole.System, text));
                    break;
                case "user" when Parts(message) is { Count: > 0 } parts:
                    messages.Add(new ChatMessage(ChatRole.User, parts));
                    break;
                case "assistant":
                    var said = new List<AIContent>();
                    if (OpenAIJson.Content(message) is { Length: > 0 } answer)
                    {
                        said.Add(new TextContent(answer));
                    }

                    foreach (var call in OpenAIJson.Items(OpenAIJson.Array(message, "tool_calls")))
                    {
                        if (!call.TryGetProperty("function", out var function) || OpenAIJson.Text(function, "name") is not { } name)
                        {
                            return (null, OpenAIChatRequest.Invalid("A tool call names its function.", "messages"));
                        }

                        said.Add(new FunctionCallContent(OpenAIJson.Text(call, "id") ?? string.Empty, name, Arguments(OpenAIJson.Text(function, "arguments"))));
                    }

                    messages.Add(new ChatMessage(ChatRole.Assistant, said));
                    break;
                case "tool" when OpenAIJson.Text(message, "tool_call_id") is { } callId:
                    messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(callId, OpenAIJson.Content(message) ?? string.Empty)]));
                    break;
                default:
                    return (null, OpenAIChatRequest.Invalid("A message is a system, user, assistant or tool message, with its content.", "messages"));
            }
        }

        return (messages, null);
    }

    /// <summary>The options of the call, or the error that refuses them.</summary>
    public static (ChatOptions? Options, IResult? Error) Options(JsonElement body)
    {
        var options = new ChatOptions
        {
            Temperature = (float?)OpenAIJson.Number(body, "temperature"),
            TopP = (float?)OpenAIJson.Number(body, "top_p"),
            PresencePenalty = (float?)OpenAIJson.Number(body, "presence_penalty"),
            FrequencyPenalty = (float?)OpenAIJson.Number(body, "frequency_penalty"),
            MaxOutputTokens = OpenAIJson.Integer(body, "max_completion_tokens") ?? OpenAIJson.Integer(body, "max_tokens"),
            Seed = OpenAIJson.Number(body, "seed") is { } seed ? (long)seed : null,
        };
        if (body.TryGetProperty("stop", out var stop))
        {
            options.StopSequences = stop.ValueKind switch
            {
                JsonValueKind.String => [stop.GetString()!],
                JsonValueKind.Array => [.. stop.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
                _ => null,
            };
        }

        if (OpenAIJson.Array(body, "tools") is { } tools)
        {
            var declared = new List<AITool>();
            foreach (var tool in tools.EnumerateArray())
            {
                if (OpenAIJson.Text(tool, "type") != "function" || !tool.TryGetProperty("function", out var function) || OpenAIJson.Text(function, "name") is not { Length: > 0 } name)
                {
                    return (null, OpenAIChatRequest.Invalid("A tool is a function with a name.", "tools"));
                }

                var parameters = function.TryGetProperty("parameters", out var schema) && schema.ValueKind == JsonValueKind.Object ? schema : _emptySchema;
                declared.Add(AIFunctionFactory.CreateDeclaration(name, OpenAIJson.Text(function, "description"), parameters));
            }

            options.Tools = declared;
        }

        if (body.TryGetProperty("tool_choice", out var choice))
        {
            options.ToolMode = choice.ValueKind switch
            {
                JsonValueKind.String when choice.GetString() == "none" => ChatToolMode.None,
                JsonValueKind.String when choice.GetString() == "required" => ChatToolMode.RequireAny,
                JsonValueKind.Object when choice.TryGetProperty("function", out var named) && OpenAIJson.Text(named, "name") is { } function => ChatToolMode.RequireSpecific(function),
                _ => ChatToolMode.Auto,
            };
        }

        if (body.TryGetProperty("parallel_tool_calls", out var parallel) && parallel.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            options.AllowMultipleToolCalls = parallel.GetBoolean();
        }

        if (body.TryGetProperty("response_format", out var format) && format.ValueKind == JsonValueKind.Object)
        {
            switch (OpenAIJson.Text(format, "type"))
            {
                case "json_object":
                    options.ResponseFormat = ChatResponseFormat.Json;
                    break;
                case "json_schema" when format.TryGetProperty("json_schema", out var described) && described.TryGetProperty("schema", out var shape) && shape.ValueKind == JsonValueKind.Object:
                    options.ResponseFormat = ChatResponseFormat.ForJsonSchema(shape, OpenAIJson.Text(described, "name"), OpenAIJson.Text(described, "description"));
                    break;
                case "json_schema":
                    return (null, OpenAIChatRequest.Invalid("A json_schema response format gives its schema.", "response_format"));
                default:
                    options.ResponseFormat = ChatResponseFormat.Text;
                    break;
            }
        }

        return (options, null);
    }

    /// <summary>The error of a model the gateway cannot give: one the caller cannot name is not found.</summary>
    public static IResult Unresolved(ModelTarget target, Error error)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(error);
        // Prism Gateway's codes for a model, a connection or a route it does not know (C2.3), and the platform's.
        return error.Code is "model.unknown" or "connection.unknown" or "route.unknown" or "model.not_permitted" or ModelsErrorCodes.ModelNotFound or ModelsErrorCodes.ModelDisabled or ModelsErrorCodes.InstanceNotFound or ModelsErrorCodes.ProviderUnknown or ModelsErrorCodes.ReferenceInvalid
            ? OpenAIChatRequest.ModelNotFound(target.Name)
            : OpenAIErrorWriter.Write(error);
    }

    // A user message's text and images.
    private static List<AIContent> Parts(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content))
        {
            return [];
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return [new TextContent(content.GetString())];
        }

        var parts = new List<AIContent>();
        foreach (var part in OpenAIJson.Items(content))
        {
            switch (OpenAIJson.Text(part, "type"))
            {
                case "text" when OpenAIJson.Text(part, "text") is { } text:
                    parts.Add(new TextContent(text));
                    break;
                case "image_url" when part.TryGetProperty("image_url", out var image) && OpenAIJson.Text(image, "url") is { } url:
                    parts.Add(url.StartsWith("data:", StringComparison.Ordinal) ? new DataContent(url) : new UriContent(new Uri(url), "image/*"));
                    break;
            }
        }

        return parts;
    }

    private static Dictionary<string, object?> Arguments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>A model's answer in the OpenAI shapes: a chat completion, or its chunks.</summary>
internal static class RawChatResponses
{
    /// <summary>The answer as a chat completion.</summary>
    public static JsonObject Completion(string id, long created, string model, ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var calls = response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToList();
        var message = new JsonObject { ["role"] = "assistant", ["content"] = response.Text is { Length: > 0 } text ? text : null };
        if (calls.Count > 0)
        {
            message["tool_calls"] = new JsonArray([.. calls.Select(call => (JsonNode)Call(call, null))]);
        }

        return new JsonObject
        {
            ["id"] = id,
            ["object"] = "chat.completion",
            ["created"] = created,
            ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = FinishReason(response.FinishReason, calls.Count > 0) }),
            ["usage"] = Usage(response.Usage),
        };
    }

    /// <summary>Streams the answer's chunks, then <c>[DONE]</c>; a failure mid-way is an error chunk.</summary>
    public static async Task StreamAsync(HttpResponse response, string id, long created, string model, IAsyncEnumerable<ChatResponseUpdate> updates, bool includeUsage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(updates);
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        await WriteAsync(response, Chunk(id, created, model, new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }, null), cancellationToken).ConfigureAwait(false);
        var calls = 0;
        ChatFinishReason? reason = null;
        UsageDetails? usage = null;
        try
        {
            await foreach (var update in updates.ConfigureAwait(false))
            {
                reason = update.FinishReason ?? reason;
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case TextContent { Text.Length: > 0 } text:
                            await WriteAsync(response, Chunk(id, created, model, new JsonObject { ["content"] = text.Text }, null), cancellationToken).ConfigureAwait(false);
                            break;
                        case TextReasoningContent { Text.Length: > 0 } reasoning:
                            await WriteAsync(response, Chunk(id, created, model, new JsonObject { ["reasoning_content"] = reasoning.Text }, null), cancellationToken).ConfigureAwait(false);
                            break;
                        case FunctionCallContent call:
                            await WriteAsync(response, Chunk(id, created, model, new JsonObject { ["tool_calls"] = new JsonArray(Call(call, calls++)) }, null), cancellationToken).ConfigureAwait(false);
                            break;
                        case UsageContent used:
                            usage = used.Details;
                            break;
                    }
                }
            }

            await WriteAsync(response, Chunk(id, created, model, new JsonObject(), FinishReason(reason, calls > 0)), cancellationToken).ConfigureAwait(false);
            if (includeUsage)
            {
                var chunk = Chunk(id, created, model, null, null);
                chunk["usage"] = Usage(usage);
                await WriteAsync(response, chunk, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client left.
            return;
        }
        catch (PortException failure)
        {
            var error = ModelErrors.From(failure);
            await WriteAsync(response, new JsonObject { ["error"] = new JsonObject { ["message"] = error.Message, ["type"] = "api_error", ["param"] = null, ["code"] = error.Code } }, cancellationToken).ConfigureAwait(false);
        }

        await response.WriteAsync("data: [DONE]\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static JsonObject Call(FunctionCallContent call, int? index)
    {
        var node = new JsonObject
        {
            ["id"] = call.CallId,
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = JsonSerializer.Serialize(call.Arguments ?? new Dictionary<string, object?>()) },
        };
        if (index is { } position)
        {
            node["index"] = position;
        }

        return node;
    }

    private static string FinishReason(ChatFinishReason? reason, bool calledTools) =>
        reason == ChatFinishReason.Length ? "length"
        : reason == ChatFinishReason.ContentFilter ? "content_filter"
        : reason == ChatFinishReason.ToolCalls || (reason is null && calledTools) ? "tool_calls"
        : "stop";

    private static JsonObject Usage(UsageDetails? usage)
    {
        var input = usage?.InputTokenCount ?? 0;
        var output = usage?.OutputTokenCount ?? 0;
        return new JsonObject { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = usage?.TotalTokenCount ?? input + output };
    }

    private static JsonObject Chunk(string id, long created, string model, JsonObject? delta, string? finishReason) => new()
    {
        ["id"] = id,
        ["object"] = "chat.completion.chunk",
        ["created"] = created,
        ["model"] = model,
        ["choices"] = delta is null ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finishReason }),
    };

    private static async Task WriteAsync(HttpResponse response, JsonObject chunk, CancellationToken cancellationToken)
    {
        await response.WriteAsync("data: " + chunk.ToJsonString() + "\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

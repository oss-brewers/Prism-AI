using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;

namespace PrismRag.Api.OpenAICompat;

/// <summary>
/// A chat completion of a published agent (<c>agent/{id}</c>, FR-API-010): the last user message is the run's query,
/// and <c>conversation_id</c> names the caller's session to continue; the run's answer streams as chunks. A run that
/// waits for a person ends the completion with a message that says what it waits for, <c>finish_reason: "stop"</c>, and
/// the extension field <c>pending_request</c> with the run and the request, which the run routes answer.
/// </summary>
internal static class AgentCompletionAdapter
{
    public static async Task<IResult> HandleAsync(HttpContext context, JsonElement body, ModelTarget target, IAgentCompletions agents, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(agents);
        if (OpenAIJson.Integer(body, "n") is > 1)
        {
            return OpenAIChatRequest.Invalid("An agent gives one choice; n is 1.", "n");
        }

        if (OpenAIJson.Array(body, "tools") is { } tools && tools.GetArrayLength() > 0)
        {
            return OpenAIChatRequest.Invalid("An agent takes no tools; its canvas holds its own.", "tools");
        }

        if (OpenAIJson.LastUserText(body) is not { } query)
        {
            return OpenAIChatRequest.Invalid("The last message is the user's question, as text.", "messages");
        }

        Guid? session = null;
        if (OpenAIJson.Text(body, OpenAIExtensions.ConversationId) is { } conversation)
        {
            if (!Guid.TryParse(conversation, out var id))
            {
                return OpenAIErrorWriter.Write(StatusCodes.Status404NotFound, $"There is no conversation {conversation}.", AgentsErrors.SessionNotFound, OpenAIExtensions.ConversationId);
            }

            session = id;
        }

        var started = await agents.StartAsync(target.Agent, query, session, cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error.Code == AgentsErrors.AgentNotFound ? OpenAIChatRequest.ModelNotFound(target.Name) : OpenAIErrorWriter.Write(started.Error);
        }

        var run = started.Value;
        var includeUsage = body.TryGetProperty("stream_options", out var options) && OpenAIJson.Flag(options, "include_usage");
        var writer = new AgentCompletionWriter(target, run, timeProvider.GetUtcNow().ToUnixTimeSeconds());
        if (!OpenAIJson.Flag(body, "stream"))
        {
            // The run goes on if the client leaves: it was asked for whole.
            await foreach (var runEvent in run.Events.ConfigureAwait(false))
            {
                writer.Read(runEvent);
            }

            await agents.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
            return writer.Failure is { } failure
                ? OpenAIErrorWriter.Write(StatusCodes.Status500InternalServerError, failure.Message, failure.Code)
                : Results.Json(writer.Completion());
        }

        await writer.WriteAsync(context.Response, includeUsage, cancellationToken).ConfigureAwait(false);
        if (!cancellationToken.IsCancellationRequested)
        {
            await agents.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
        }

        return Results.Empty;
    }
}

/// <summary>A run's events as an OpenAI chat completion, or as its chunks.</summary>
internal sealed class AgentCompletionWriter(ModelTarget target, AgentCompletionRun run, long created)
{
    // The fields of a request's data that may say what it asks, in the order they are looked for.
    private static readonly string[] _promptFields = ["prompt", "message", "question", "title", "text"];

    private readonly StringBuilder _content = new();
    private long _input;
    private long _output;

    /// <summary>What the run waits for, once it waits.</summary>
    public JsonObject? Pending { get; private set; }

    /// <summary>Why the run ended without an answer, once it did.</summary>
    public (string Message, string? Code)? Failure { get; private set; }

    private string Id => "chatcmpl-" + run.Run.Value.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>Reads an event; answers the delta it adds to the answer, if any.</summary>
    public JsonObject? Read(RunEventDto runEvent)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        var data = runEvent.Data;
        switch (runEvent.Type)
        {
            case RunEventTypes.ContentDelta when OpenAIJson.Text(data, "text") is { Length: > 0 } text:
                _content.Append(text);
                return new JsonObject { ["content"] = text };
            case RunEventTypes.ReasoningDelta when OpenAIJson.Text(data, "text") is { Length: > 0 } reasoning:
                return new JsonObject { ["reasoning_content"] = reasoning };
            case RunEventTypes.NodeCompleted when data.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object:
                _input += OpenAIJson.Number(usage, "inputTokens") is { } input ? (long)input : 0;
                _output += OpenAIJson.Number(usage, "outputTokens") is { } output ? (long)output : 0;
                return null;
            case RunEventTypes.InputRequested or RunEventTypes.ApprovalRequested:
                Pending = new JsonObject
                {
                    ["run_id"] = run.Run.ToString(),
                    ["request_id"] = OpenAIJson.Text(data, "requestId"),
                    ["kind"] = runEvent.Type == RunEventTypes.ApprovalRequested ? "approval" : "input",
                    ["node_id"] = runEvent.NodeId,
                    ["data"] = Asked(data) is { } asked ? JsonNode.Parse(asked.GetRawText()) : null,
                };
                return null;
            case RunEventTypes.RunFailed or RunEventTypes.RunCancelled or RunEventTypes.RunExpired:
                Failure = (OpenAIJson.Text(data, "detail") ?? OpenAIJson.Text(data, "title") ?? "The agent's run failed.", OpenAIJson.Text(data, "code") ?? runEvent.Type);
                return null;
            default:
                return null;
        }
    }

    /// <summary>The whole answer as a chat completion.</summary>
    public JsonObject Completion()
    {
        var content = _content.ToString();
        if (Describe() is { } waiting)
        {
            content = content.Length == 0 ? waiting : $"{content}\n\n{waiting}";
        }

        var completion = new JsonObject
        {
            ["id"] = Id,
            ["object"] = "chat.completion",
            ["created"] = created,
            ["model"] = target.Name,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = new JsonObject { ["role"] = "assistant", ["content"] = content }, ["finish_reason"] = "stop" }),
            ["usage"] = Usage(),
        };
        Extend(completion);
        return completion;
    }

    /// <summary>Streams the chunks of the answer, then <c>[DONE]</c>.</summary>
    public async Task WriteAsync(HttpResponse response, bool includeUsage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        await WriteAsync(response, Chunk(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }, null), cancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var runEvent in run.Events.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (Read(runEvent) is { } delta)
                {
                    await WriteAsync(response, Chunk(delta, null), cancellationToken).ConfigureAwait(false);
                }
            }

            if (Failure is { } failure)
            {
                await WriteAsync(response, new JsonObject { ["error"] = new JsonObject { ["message"] = failure.Message, ["type"] = "api_error", ["param"] = null, ["code"] = failure.Code } }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                if (Describe() is { } waiting)
                {
                    await WriteAsync(response, Chunk(new JsonObject { ["content"] = _content.Length == 0 ? waiting : $"\n\n{waiting}" }, null), cancellationToken).ConfigureAwait(false);
                }

                var last = Chunk(new JsonObject(), "stop");
                Extend(last);
                await WriteAsync(response, last, cancellationToken).ConfigureAwait(false);
                if (includeUsage)
                {
                    var usage = Chunk(null, null);
                    usage["usage"] = Usage();
                    await WriteAsync(response, usage, cancellationToken).ConfigureAwait(false);
                }
            }

            await response.WriteAsync("data: [DONE]\n\n", cancellationToken).ConfigureAwait(false);
            await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client left; the run goes on, and its answer is in its session.
        }
    }

    // What a node asked: the data of its request, inside the envelope of the node and the kind of request.
    private static JsonElement? Asked(JsonElement data)
    {
        if (!data.TryGetProperty("data", out var request) || request.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return request.TryGetProperty("nodeId", out _) && request.TryGetProperty("data", out var inner) ? inner : request;
    }

    // What the run waits for, said to the caller, with the route that answers it.
    private string? Describe()
    {
        if (Pending is not { } pending)
        {
            return null;
        }

        var asked = pending["data"] as JsonObject;
        var prompt = _promptFields
            .Select(name => asked?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null)
            .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        var what = (string?)pending["kind"] == "approval" ? "an approval" : "your input";
        var route = $"/api/v1/agents/{target.Agent}/runs/{run.Run}/{((string?)pending["kind"] == "approval" ? "approvals" : "responses")}";
        return prompt is null
            ? $"The agent waits for {what}. Answer request {(string?)pending["request_id"]} with POST {route}."
            : $"The agent waits for {what}: {prompt} Answer request {(string?)pending["request_id"]} with POST {route}.";
    }

    private void Extend(JsonObject message)
    {
        message[OpenAIExtensions.ConversationId] = run.Session.ToString();
        message[OpenAIExtensions.RunId] = run.Run.ToString();
        if (Pending is { } pending)
        {
            message[OpenAIExtensions.PendingRequest] = pending.DeepClone();
        }
    }

    private JsonObject Usage() => new() { ["prompt_tokens"] = _input, ["completion_tokens"] = _output, ["total_tokens"] = _input + _output };

    private JsonObject Chunk(JsonObject? delta, string? finishReason) => new()
    {
        ["id"] = Id,
        ["object"] = "chat.completion.chunk",
        ["created"] = created,
        ["model"] = target.Name,
        ["choices"] = delta is null ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finishReason }),
    };

    private static async Task WriteAsync(HttpResponse response, JsonObject chunk, CancellationToken cancellationToken)
    {
        await response.WriteAsync("data: " + chunk.ToJsonString() + "\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

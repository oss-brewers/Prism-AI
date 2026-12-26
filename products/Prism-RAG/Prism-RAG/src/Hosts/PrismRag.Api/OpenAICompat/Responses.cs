using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Agents.Contracts;
using PrismRag.AI.Runs;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Api.OpenAICompat;

/// <summary>The settings of the Responses-style endpoint (section <c>Prism:Rag:Adapters:Responses</c>).</summary>
internal sealed class ResponsesSettings
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Adapters:Responses";

    /// <summary>Whether <c>POST /openai/v1/responses</c> is served; off by default (WP-10.6).</summary>
    public bool Enabled { get; set; }

    /// <summary>The settings as the configuration gives them.</summary>
    public static ResponsesSettings Of(IConfiguration configuration) => configuration.GetSection(Section).Get<ResponsesSettings>() ?? new ResponsesSettings();
}

/// <summary>
/// The Responses-style endpoint for agents (FR-API-011, WP-10.6) at <c>POST /openai/v1/responses</c>, beside the chat
/// completions of the OpenAI-compatible API, whose conventions it shares (the scope <c>chat:use</c>, the OpenAI error
/// shape, the extension fields <c>conversation_id</c> and <c>run_id</c>). <c>model</c> names a published agent as
/// <c>agent/{id}</c>; <c>input</c> is the user's question as text, or the input items whose last is the user's message.
/// The response's <c>output</c> holds the run's items in order: <c>reasoning</c> items with the model's reasoning,
/// <c>function_call</c> and <c>function_call_output</c> items for the tools the agent called, and the <c>message</c>
/// with the answer. With <c>stream</c> the same arrives as the Responses event stream.
/// </summary>
internal static class ResponsesEndpoint
{
    /// <summary>The fields of a request that are accepted; any other is refused.</summary>
    public static IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "model", "input", "stream", "instructions", "metadata", "store", "user", "temperature", "top_p", "max_produced",
        "parallel_tool_calls", "reasoning", "text", "truncation", "service_tier", "include", "safety_identifier", "prompt_cache_key",
        OpenAIExtensions.ConversationId,
    };

    public static async Task<IResult> HandleAsync(HttpContext context, JsonElement body, IAgentCompletions agents, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(agents);
        if (body.ValueKind != JsonValueKind.Object)
        {
            return OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, "The body is a JSON object.");
        }

        if (body.TryGetProperty("tools", out _))
        {
            return OpenAIChatRequest.Invalid("An agent takes no tools; its canvas holds its own.", "tools");
        }

        foreach (var property in body.EnumerateObject())
        {
            if (!Fields.Contains(property.Name))
            {
                return OpenAIChatRequest.Invalid($"Unknown field {property.Name}. The Responses endpoint takes the OpenAI fields of an agent's run and conversation_id.", property.Name);
            }
        }

        var model = OpenAIJson.Text(body, "model") ?? string.Empty;
        if (ModelTargetResolver.Resolve(model) is not { Kind: ModelTargetKind.Agent } target)
        {
            return OpenAIErrorWriter.Write(StatusCodes.Status404NotFound, $"The Responses endpoint answers published agents: give the model as agent/{{id}}, not '{model}'.", "model_not_found", "model");
        }

        if (Question(body) is not { } query)
        {
            return OpenAIChatRequest.Invalid("The input is the user's question: text, or input items whose last is the user's message.", "input");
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
        var writer = new ResponsesWriter(target.Name, target.Agent, run, timeProvider.GetUtcNow().ToUnixTimeSeconds());
        if (!OpenAIJson.Flag(body, "stream"))
        {
            // The run goes on if the client leaves: it was asked for whole.
            await foreach (var runEvent in run.Events.ConfigureAwait(false))
            {
                writer.Read(runEvent);
            }

            await agents.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
            return writer.Failure is { } failure && writer.Output.Count == 0
                ? OpenAIErrorWriter.Write(StatusCodes.Status500InternalServerError, failure.Message, failure.Code)
                : Results.Json(writer.Response());
        }

        await writer.WriteAsync(context.Response, cancellationToken).ConfigureAwait(false);
        if (!cancellationToken.IsCancellationRequested)
        {
            await agents.RecordAsync(run.Run, CancellationToken.None).ConfigureAwait(false);
        }

        return Results.Empty;
    }

    /// <summary>The user's question: the input as text, or the text of the last input item when it is the user's message.</summary>
    public static string? Question(JsonElement body)
    {
        if (!body.TryGetProperty("input", out var input))
        {
            return null;
        }

        if (input.ValueKind == JsonValueKind.String)
        {
            return input.GetString() is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text) ? text : null;
        }

        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() == 0)
        {
            return null;
        }

        var last = input[input.GetArrayLength() - 1];
        if (OpenAIJson.Text(last, "role") != "user" || !last.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        var parts = OpenAIJson.Items(content)
            .Where(part => OpenAIJson.Text(part, "type") is "input_text" or "text")
            .Select(part => OpenAIJson.Text(part, "text"))
            .OfType<string>()
            .ToList();
        return parts.Count > 0 ? string.Concat(parts) : null;
    }
}

/// <summary>A run's events as a Responses-style response, or as its event stream.</summary>
internal sealed class ResponsesWriter(string model, AgentId agent, AgentCompletionRun run, long created)
{
    private readonly StringBuilder _answer = new();
    private readonly StringBuilder _reasoning = new();
    private readonly List<JsonObject> _output = [];
    private string? _waiting;
    private long _input;
    private long _produced;
    private int _sequence;

    /// <summary>The items the run has produced so far, the answer and the reasoning in progress left out.</summary>
    public IReadOnlyList<JsonObject> Output => _output;

    /// <summary>Why the run ended without an answer, once it did.</summary>
    public (string Message, string? Code)? Failure { get; private set; }

    private string Id => "resp_" + run.Run.Value.ToString("N", CultureInfo.InvariantCulture);

    private string MessageId => "msg_" + run.Run.Value.ToString("N", CultureInfo.InvariantCulture);

    private string ReasoningId => $"rs_{run.Run.Value.ToString("N", CultureInfo.InvariantCulture)}_{_output.Count}";

    /// <summary>Reads an event; answers the stream events it adds, in order.</summary>
    public IReadOnlyList<JsonObject> Read(RunEventDto runEvent)
    {
        ArgumentNullException.ThrowIfNull(runEvent);
        var data = runEvent.Data;
        var events = new List<JsonObject>();
        switch (runEvent.Type)
        {
            case RunEventTypes.ReasoningDelta when OpenAIJson.Text(data, "text") is { Length: > 0 } reasoning:
                if (_reasoning.Length == 0)
                {
                    events.Add(Event("response.output_item.added", new JsonObject { ["output_index"] = _output.Count, ["item"] = Reasoning(string.Empty, "in_progress") }));
                }

                _reasoning.Append(reasoning);
                events.Add(Event("response.reasoning_summary_text.delta", new JsonObject { ["item_id"] = ReasoningId, ["output_index"] = _output.Count, ["summary_index"] = 0, ["delta"] = reasoning }));
                break;
            case RunEventTypes.ContentDelta when OpenAIJson.Text(data, "text") is { Length: > 0 } text:
                events.AddRange(CloseReasoning());
                if (_answer.Length == 0)
                {
                    events.Add(Event("response.output_item.added", new JsonObject { ["output_index"] = _output.Count, ["item"] = Message(string.Empty, "in_progress") }));
                    events.Add(Event("response.content_part.added", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["part"] = Text(string.Empty) }));
                }

                _answer.Append(text);
                events.Add(Event("response.output_text.delta", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["delta"] = text }));
                break;
            case RunEventTypes.ToolStarted:
                events.AddRange(CloseReasoning());
                var call = new JsonObject
                {
                    ["type"] = "function_call",
                    ["id"] = "fc_" + (OpenAIJson.Text(data, "callId") ?? _output.Count.ToString(CultureInfo.InvariantCulture)),
                    ["call_id"] = OpenAIJson.Text(data, "callId"),
                    ["name"] = OpenAIJson.Text(data, "name"),
                    ["arguments"] = data.TryGetProperty("arguments", out var arguments) ? arguments.GetRawText() : "{}",
                    ["status"] = "completed",
                };
                events.AddRange(Add(call));
                break;
            case RunEventTypes.ToolCompleted:
                var result = new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["id"] = "fco_" + (OpenAIJson.Text(data, "callId") ?? _output.Count.ToString(CultureInfo.InvariantCulture)),
                    ["call_id"] = OpenAIJson.Text(data, "callId"),
                    ["output"] = data.TryGetProperty("result", out var output) ? (output.ValueKind == JsonValueKind.String ? output.GetString() : output.GetRawText()) : string.Empty,
                    ["status"] = "completed",
                };
                events.AddRange(Add(result));
                break;
            case RunEventTypes.NodeCompleted when data.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object:
                _input += OpenAIJson.Number(usage, "inputTokens") is { } input ? (long)input : 0;
                _produced += OpenAIJson.Number(usage, "outputTokens") is { } produced ? (long)produced : 0;
                break;
            case RunEventTypes.InputRequested or RunEventTypes.ApprovalRequested:
                var kind = runEvent.Type == RunEventTypes.ApprovalRequested ? "approvals" : "responses";
                _waiting = $"The agent waits for {(kind == "approvals" ? "an approval" : "your input")}. Answer request {OpenAIJson.Text(data, "requestId")} with POST /api/v1/agents/{agent}/runs/{run.Run}/{kind}.";
                break;
            case RunEventTypes.RunFailed or RunEventTypes.RunCancelled or RunEventTypes.RunExpired:
                Failure = (OpenAIJson.Text(data, "detail") ?? OpenAIJson.Text(data, "title") ?? "The agent's run failed.", OpenAIJson.Text(data, "code") ?? runEvent.Type);
                break;
        }

        return events;
    }

    /// <summary>The whole response.</summary>
    public JsonObject Response()
    {
        var output = new JsonArray([.. _output.Select(item => (JsonNode)item.DeepClone())]);
        if (_reasoning.Length > 0)
        {
            output.Add(Reasoning(_reasoning.ToString(), "completed"));
        }

        var answer = Answer();
        if (answer.Length > 0)
        {
            output.Add(Message(answer, "completed"));
        }

        return Envelope(Failure is null ? (_waiting is null ? "completed" : "incomplete") : "failed", output);
    }

    /// <summary>Streams the response's events, then <c>[DONE]</c>.</summary>
    public async Task WriteAsync(HttpResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        await SendAsync(response, Event("response.created", new JsonObject { ["response"] = Envelope("in_progress", []) }), cancellationToken).ConfigureAwait(false);
        await SendAsync(response, Event("response.in_progress", new JsonObject { ["response"] = Envelope("in_progress", []) }), cancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var runEvent in run.Events.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                foreach (var streamed in Read(runEvent))
                {
                    await SendAsync(response, streamed, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var closing in CloseReasoning())
            {
                await SendAsync(response, closing, cancellationToken).ConfigureAwait(false);
            }

            if (_answer.Length > 0 || _waiting is not null)
            {
                if (_answer.Length == 0)
                {
                    await SendAsync(response, Event("response.output_item.added", new JsonObject { ["output_index"] = _output.Count, ["item"] = Message(string.Empty, "in_progress") }), cancellationToken).ConfigureAwait(false);
                }

                var answer = Answer();
                await SendAsync(response, Event("response.output_text.done", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["text"] = answer }), cancellationToken).ConfigureAwait(false);
                await SendAsync(response, Event("response.output_item.done", new JsonObject { ["output_index"] = _output.Count, ["item"] = Message(answer, "completed") }), cancellationToken).ConfigureAwait(false);
            }

            var final = Response();
            var kind = Failure is null ? (_waiting is null ? "response.completed" : "response.incomplete") : "response.failed";
            await SendAsync(response, Event(kind, new JsonObject { ["response"] = final }), cancellationToken).ConfigureAwait(false);
            await response.WriteAsync("data: [DONE]\n\n", cancellationToken).ConfigureAwait(false);
            await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client left; the run goes on, and its answer is in its session.
        }
    }

    private string Answer()
    {
        var answer = _answer.ToString();
        return _waiting is null ? answer : answer.Length == 0 ? _waiting : $"{answer}\n\n{_waiting}";
    }

    // The reasoning so far becomes an item of its own once something else follows it.
    private List<JsonObject> CloseReasoning()
    {
        if (_reasoning.Length == 0)
        {
            return [];
        }

        var item = Reasoning(_reasoning.ToString(), "completed");
        var events = new List<JsonObject>
        {
            Event("response.reasoning_summary_text.done", new JsonObject { ["item_id"] = ReasoningId, ["output_index"] = _output.Count, ["summary_index"] = 0, ["text"] = _reasoning.ToString() }),
        };
        _reasoning.Clear();
        events.AddRange(Add(item));
        return events;
    }

    private List<JsonObject> Add(JsonObject item)
    {
        var index = _output.Count;
        _output.Add(item);
        return
        [
            Event("response.output_item.added", new JsonObject { ["output_index"] = index, ["item"] = item.DeepClone() }),
            Event("response.output_item.done", new JsonObject { ["output_index"] = index, ["item"] = item.DeepClone() }),
        ];
    }

    private JsonObject Reasoning(string text, string status) => new()
    {
        ["type"] = "reasoning",
        ["id"] = ReasoningId,
        ["status"] = status,
        ["summary"] = text.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "summary_text", ["text"] = text }),
    };

    private JsonObject Message(string text, string status) => new()
    {
        ["type"] = "message",
        ["id"] = MessageId,
        ["role"] = "assistant",
        ["status"] = status,
        ["content"] = text.Length == 0 && status != "completed" ? new JsonArray() : new JsonArray(Text(text)),
    };

    private static JsonObject Text(string text) => new() { ["type"] = "output_text", ["text"] = text, ["annotations"] = new JsonArray() };

    private JsonObject Envelope(string status, JsonArray output)
    {
        var envelope = new JsonObject
        {
            ["id"] = Id,
            ["object"] = "response",
            ["created_at"] = created,
            ["status"] = status,
            ["model"] = model,
            ["output"] = output,
            ["usage"] = new JsonObject { ["input_tokens"] = _input, ["output_tokens"] = _produced, ["total_tokens"] = _input + _produced },
            [OpenAIExtensions.ConversationId] = run.Session.ToString(),
            [OpenAIExtensions.RunId] = run.Run.ToString(),
        };
        if (Failure is { } failure)
        {
            envelope["error"] = new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message };
        }

        if (status == "incomplete")
        {
            envelope["incomplete_details"] = new JsonObject { ["reason"] = "waiting_for_input" };
        }

        return envelope;
    }

    private JsonObject Event(string type, JsonObject fields)
    {
        fields["type"] = type;
        fields["sequence_number"] = _sequence++;
        return fields;
    }

    private static async Task SendAsync(HttpResponse response, JsonObject streamed, CancellationToken cancellationToken)
    {
        await response.WriteAsync($"event: {(string?)streamed["type"]}\ndata: {streamed.ToJsonString()}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

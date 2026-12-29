using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>
/// A run as a response of <c>POST /openai/v1/responses</c> (L07, section 9; moved from Prism-RAG's Responses-style endpoint and rewritten over
/// Studio's events, T9.5): <c>output</c> holds the run's items in order, <c>reasoning</c> items with the model's reasoning, <c>function_call</c>
/// and <c>function_call_output</c> items for the tools the app's design called, and the <c>message</c> with the answer. A parked run is
/// <c>incomplete</c> with <c>prism.pending</c>; a failed one is <c>failed</c> with its error. Streamed, the same arrives as the Responses event
/// stream, every event numbered.
/// </summary>
/// <param name="turn">The request.</param>
/// <param name="answer">What the run says, read as it goes.</param>
/// <param name="created">When the response was made, in Unix seconds.</param>
public sealed class ResponsesWriter(OpenAiTurn turn, OpenAiAnswer answer, long created) : IOpenAiWriter
{
    private readonly StringBuilder _answer = new();
    private readonly StringBuilder _reasoning = new();
    private readonly List<JsonObject> _output = [];
    private readonly MarkerRewriter _markers = new(turn.InlineCitations);
    private bool _messageOpen;
    private int _sequence;

    /// <inheritdoc />
    public OpenAiAnswer Answer => answer;

    /// <summary>The items the run has produced so far, the answer and the reasoning in progress left out.</summary>
    public IReadOnlyList<JsonObject> Output => _output;

    private string Id => OpenAiAnswer.IdOf("resp_", answer.Run);

    private string MessageId => OpenAiAnswer.IdOf("msg_", answer.Run);

    private string ReasoningId => $"{OpenAiAnswer.IdOf("rs_", answer.Run)}_{_output.Count.ToString(CultureInfo.InvariantCulture)}";

    /// <inheritdoc />
    public IReadOnlyList<string> Opening() =>
    [
        Frame(Event("response.created", new JsonObject { ["response"] = Envelope("in_progress", []) })),
        Frame(Event("response.in_progress", new JsonObject { ["response"] = Envelope("in_progress", []) })),
    ];

    /// <inheritdoc />
    public IReadOnlyList<string> Read(StudioEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        answer.Read(item);
        var data = item.Data;
        var events = new List<JsonObject>();
        switch (item.Type)
        {
            case "reasoning.delta" when OpenAiRequests.Text(data, "text") is { Length: > 0 } reasoning:
                if (_reasoning.Length == 0)
                {
                    events.Add(Event("response.output_item.added", new JsonObject { ["output_index"] = _output.Count, ["item"] = Reasoning(string.Empty, "in_progress") }));
                }

                _reasoning.Append(reasoning);
                events.Add(Event("response.reasoning_summary_text.delta", new JsonObject { ["item_id"] = ReasoningId, ["output_index"] = _output.Count, ["summary_index"] = 0, ["delta"] = reasoning }));
                break;
            case "content.delta" when OpenAiRequests.Text(data, "text") is { Length: > 0 } delta:
                var text = _markers.Push(delta);
                if (text.Length > 0)
                {
                    events.AddRange(CloseReasoning());
                    events.AddRange(OpenMessage());
                    _answer.Append(text);
                    events.Add(Event("response.output_text.delta", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["delta"] = text }));
                }

                break;
            case "tool.started":
                events.AddRange(CloseReasoning());
                events.AddRange(Add(new JsonObject
                {
                    ["type"] = "function_call",
                    ["id"] = "fc_" + (OpenAiRequests.Text(data, "toolCallId") ?? _output.Count.ToString(CultureInfo.InvariantCulture)),
                    ["call_id"] = OpenAiRequests.Text(data, "toolCallId"),
                    ["name"] = OpenAiRequests.Text(data, "name"),
                    ["arguments"] = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("arguments", out var arguments) ? Raw(arguments) : "{}",
                    ["status"] = "completed",
                }));
                break;
            case "tool.completed":
                events.AddRange(Add(new JsonObject
                {
                    ["type"] = "function_call_output",
                    ["id"] = "fco_" + (OpenAiRequests.Text(data, "toolCallId") ?? _output.Count.ToString(CultureInfo.InvariantCulture)),
                    ["call_id"] = OpenAiRequests.Text(data, "toolCallId"),
                    ["output"] = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("result", out var result) ? Raw(result) : OpenAiRequests.Text(data, "status") ?? string.Empty,
                    ["status"] = "completed",
                }));
                break;
        }

        return [.. events.Select(Frame)];
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Closing()
    {
        var events = new List<JsonObject>();
        events.AddRange(CloseReasoning());
        var rest = _markers.Flush();
        var text = Text();
        if (answer.Failure is null && (text.Length > 0 || _messageOpen))
        {
            events.AddRange(OpenMessage());
            var delta = _answer.Length == 0 ? text : rest;
            if (delta.Length > 0)
            {
                _answer.Append(delta);
                events.Add(Event("response.output_text.delta", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["delta"] = delta }));
            }

            events.Add(Event("response.output_text.done", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["text"] = text }));
            events.Add(Event("response.content_part.done", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["part"] = Part(text) }));
            events.Add(Event("response.output_item.done", new JsonObject { ["output_index"] = _output.Count, ["item"] = Message(text, "completed") }));
        }

        var status = Status();
        events.Add(Event(status switch { "failed" => "response.failed", "incomplete" => "response.incomplete", _ => "response.completed" }, new JsonObject { ["response"] = Response() }));
        return [.. events.Select(Frame)];
    }

    /// <inheritdoc />
    public IResult Whole() => Results.Text(Response().ToJsonString(), "application/json");

    /// <summary>The whole response.</summary>
    public JsonObject Response()
    {
        var output = new JsonArray([.. _output.Select(item => (JsonNode)item.DeepClone())]);
        if (_reasoning.Length > 0)
        {
            output.Add(Reasoning(_reasoning.ToString(), "completed"));
        }

        var text = Text();
        if (answer.Failure is null && text.Length > 0)
        {
            output.Add(Message(text, "completed"));
        }

        return Envelope(Status(), output);
    }

    private string Status() => answer.Failure is not null ? "failed" : answer.Pending is not null ? "incomplete" : "completed";

    // The answer's text, as the chat completion gives it.
    private string Text()
    {
        var text = answer.CompletedText is { } final
            ? (turn.InlineCitations ? InlineCitations.Insert(final, answer.Citations) : final)
            : _answer.ToString();
        return text.Length == 0 && answer.Question is { } question ? question : text;
    }

    private List<JsonObject> OpenMessage()
    {
        if (_messageOpen)
        {
            return [];
        }

        _messageOpen = true;
        return
        [
            Event("response.output_item.added", new JsonObject { ["output_index"] = _output.Count, ["item"] = Message(string.Empty, "in_progress") }),
            Event("response.content_part.added", new JsonObject { ["item_id"] = MessageId, ["output_index"] = _output.Count, ["content_index"] = 0, ["part"] = Part(string.Empty) }),
        ];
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
        _output.Add(item);
        events.Add(Event("response.output_item.done", new JsonObject { ["output_index"] = _output.Count - 1, ["item"] = item.DeepClone() }));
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
        ["content"] = text.Length == 0 && status != "completed" ? new JsonArray() : new JsonArray(Part(text)),
    };

    private static JsonObject Part(string text) => new() { ["type"] = "output_text", ["text"] = text, ["annotations"] = new JsonArray() };

    private JsonObject Envelope(string status, JsonArray output)
    {
        var envelope = new JsonObject
        {
            ["id"] = Id,
            ["object"] = "response",
            ["created_at"] = created,
            ["status"] = status,
            ["model"] = turn.Model,
            ["output"] = output,
            ["parallel_tool_calls"] = false,
            ["tool_choice"] = "none",
            ["tools"] = new JsonArray(),
            ["error"] = answer.Failure is { } failure ? new JsonObject { ["code"] = failure.Code, ["message"] = failure.Message } : null,
            ["incomplete_details"] = status == "incomplete" ? new JsonObject { ["reason"] = "prism.pending" } : null,
            ["usage"] = new JsonObject
            {
                ["input_tokens"] = answer.InputTokens,
                ["output_tokens"] = answer.OutputTokens,
                ["total_tokens"] = answer.InputTokens + answer.OutputTokens,
            },
        };
        answer.Extend(envelope);
        return envelope;
    }

    private JsonObject Event(string type, JsonObject fields)
    {
        fields["type"] = type;
        fields["sequence_number"] = _sequence++;
        return fields;
    }

    private static string Raw(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();

    private static string Frame(JsonObject streamed) => $"event: {(string?)streamed["type"]}\ndata: {streamed.ToJsonString()}\n\n";
}

using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>A writer of one of OpenAI's shapes from a run's events: the frames of its stream, or the whole answer.</summary>
public interface IOpenAiWriter
{
    /// <summary>What the run's events said.</summary>
    OpenAiAnswer Answer { get; }

    /// <summary>The frames that open the stream.</summary>
    IReadOnlyList<string> Opening();

    /// <summary>Reads an event; the frames it adds to the stream.</summary>
    IReadOnlyList<string> Read(StudioEvent item);

    /// <summary>The frames that close the stream, once the answer has ended.</summary>
    IReadOnlyList<string> Closing();

    /// <summary>The whole answer, or the error of a run that failed.</summary>
    IResult Whole();
}

/// <summary>A run as a chat completion (L07, section 9): <c>content.delta</c> as <c>choices[0].delta.content</c>, with <c>[n]</c> markers inline
/// by default; reasoning as <c>reasoning_content</c> only when <c>include_reasoning</c> asks; a parked run's request as <c>prism.pending</c> on the
/// last chunk, whose <c>finish_reason</c> is <c>stop</c>, never <c>requires_action</c>; <c>run.completed</c> as that chunk with <c>usage</c>; a
/// failure as OpenAI's error object with the run's code.</summary>
/// <param name="turn">The request.</param>
/// <param name="answer">What the run says, read as it goes.</param>
/// <param name="created">When the completion was made, in Unix seconds.</param>
public sealed class ChatCompletionWriter(OpenAiTurn turn, OpenAiAnswer answer, long created) : IOpenAiWriter
{
    private readonly StringBuilder _content = new();
    private readonly StringBuilder _reasoning = new();
    private readonly MarkerRewriter _markers = new(turn.InlineCitations);

    /// <inheritdoc />
    public OpenAiAnswer Answer => answer;

    private string Id => OpenAiAnswer.IdOf("chatcmpl-", answer.Run);

    /// <inheritdoc />
    public IReadOnlyList<string> Opening() => [Frame(Chunk(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }, null))];

    /// <inheritdoc />
    public IReadOnlyList<string> Read(StudioEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        answer.Read(item);
        switch (item.Type)
        {
            case "content.delta" when OpenAiRequests.Text(item.Data, "text") is { Length: > 0 } delta:
                var text = _markers.Push(delta);
                _content.Append(text);
                return text.Length > 0 ? [Frame(Chunk(new JsonObject { ["content"] = text }, null))] : [];
            case "reasoning.delta" when OpenAiRequests.Text(item.Data, "text") is { Length: > 0 } reasoning:
                _reasoning.Append(reasoning);
                return turn.IncludeReasoning ? [Frame(Chunk(new JsonObject { ["reasoning_content"] = reasoning }, null))] : [];
            default:
                return [];
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Closing()
    {
        var frames = new List<string>();
        var rest = _markers.Flush();
        _content.Append(rest);
        if (answer.Failure is { } failure)
        {
            frames.Add(Frame(OpenAiErrors.Body(500, failure.Message, failure.Code)));
        }
        else
        {
            // An answer that came whole, without deltas, is written as one chunk.
            if (_content.Length == 0 && Text() is { Length: > 0 } whole)
            {
                frames.Add(Frame(Chunk(new JsonObject { ["content"] = whole }, null)));
            }
            else if (rest.Length > 0)
            {
                frames.Add(Frame(Chunk(new JsonObject { ["content"] = rest }, null)));
            }

            var last = Chunk(new JsonObject(), "stop");
            last["usage"] = Usage();
            answer.Extend(last);
            frames.Add(Frame(last));
        }

        frames.Add("data: [DONE]\n\n");
        return frames;
    }

    /// <inheritdoc />
    public IResult Whole()
    {
        if (answer.Failure is { } failure)
        {
            return OpenAiErrors.Result(500, failure.Message, failure.Code);
        }

        var message = new JsonObject { ["role"] = "assistant", ["content"] = Text() };
        if (turn.IncludeReasoning && _reasoning.Length > 0)
        {
            message["reasoning_content"] = _reasoning.ToString();
        }

        var completion = new JsonObject
        {
            ["id"] = Id,
            ["object"] = "chat.completion",
            ["created"] = created,
            ["model"] = turn.Model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = "stop", ["logprobs"] = null }),
            ["usage"] = Usage(),
        };
        answer.Extend(completion);
        return Results.Text(completion.ToJsonString(), "application/json");
    }

    // The answer's text: the run's final text with its citations inline (or the deltas as streamed when it gave none), or the question of a run
    // that parked without saying anything else.
    private string Text()
    {
        var text = answer.CompletedText is { } final
            ? (turn.InlineCitations ? InlineCitations.Insert(final, answer.Citations) : final)
            : _content.ToString();
        return text.Length == 0 && answer.Question is { } question ? question : text;
    }

    private JsonObject Usage() => new()
    {
        ["prompt_tokens"] = answer.InputTokens,
        ["completion_tokens"] = answer.OutputTokens,
        ["total_tokens"] = answer.InputTokens + answer.OutputTokens,
    };

    private JsonObject Chunk(JsonObject? delta, string? finishReason) => new()
    {
        ["id"] = Id,
        ["object"] = "chat.completion.chunk",
        ["created"] = created,
        ["model"] = turn.Model,
        ["choices"] = delta is null ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finishReason }),
    };

    private static string Frame(JsonObject chunk) => "data: " + chunk.ToJsonString() + "\n\n";
}

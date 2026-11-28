using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Conversations.Contracts;

namespace PrismRag.Conversations.Completions;

/// <summary>
/// Turns the updates of an agent run into completion events (product document 05, section 4.1): answer text into
/// <c>content.delta</c>, reasoning into <c>reasoning.delta</c> and nothing else, and the usage of every model call
/// added up for the one <c>usage</c> event. It keeps the whole answer and reasoning for the stored message.
/// </summary>
internal sealed class CompletionEventProjector
{
    private readonly StringBuilder _text = new();
    private readonly StringBuilder _reasoning = new();
    private long _input;
    private long _output;
    private long _cached;
    private long _reasoningTokens;

    /// <summary>The answer so far, cleaned.</summary>
    public string Text => _text.ToString();

    /// <summary>The reasoning so far, cleaned; null when there was none.</summary>
    public string? Reasoning => _reasoning.Length > 0 ? _reasoning.ToString() : null;

    /// <summary>Why the model stopped, as it last said.</summary>
    public string? FinishReason { get; private set; }

    /// <summary>The tokens of every model call of the run.</summary>
    public CompletionUsage Usage => new(_input, _output, _cached, _reasoningTokens);

    /// <summary>The events of one update, in its order.</summary>
    public IEnumerable<(string Name, CompletionEvent Data)> Project(AgentResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.FinishReason is { } finish)
        {
            FinishReason = finish.Value;
        }

        foreach (var content in update.Contents)
        {
            switch (content)
            {
                case TextReasoningContent { Text.Length: > 0 } reasoning:
                    var thought = OutputSanitizer.Clean(reasoning.Text);
                    _reasoning.Append(thought);
                    yield return (CompletionEvents.ReasoningDelta, new CompletionEvent { Text = thought });
                    break;
                case TextContent { Text.Length: > 0 } text:
                    var said = OutputSanitizer.Clean(text.Text);
                    _text.Append(said);
                    yield return (CompletionEvents.ContentDelta, new CompletionEvent { Text = said });
                    break;
                case UsageContent { Details: var details }:
                    Add(details);
                    break;
            }
        }
    }

    /// <summary>Adds the usage a model call reported.</summary>
    public void Add(UsageDetails? details)
    {
        if (details is null)
        {
            return;
        }

        _input += details.InputTokenCount ?? 0;
        _output += details.OutputTokenCount ?? 0;
        _cached += details.CachedInputTokenCount ?? 0;
        _reasoningTokens += details.ReasoningTokenCount ?? 0;
    }

    /// <summary>Sets the answer without a model call, as an empty response gives it.</summary>
    public void Answer(string text)
    {
        _text.Clear().Append(OutputSanitizer.Clean(text));
        FinishReason = "stop";
    }
}

/// <summary>
/// Cleans what a model writes before it is streamed or stored: control characters other than tab, line feed and carriage
/// return are removed. Markdown is left as it is; clients render it without raw HTML, so a tag in an answer is shown as
/// text and never run.
/// </summary>
internal static class OutputSanitizer
{
    public static string Clean(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!text.Any(IsRemoved))
        {
            return text;
        }

        var kept = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!IsRemoved(character))
            {
                kept.Append(character);
            }
        }

        return kept.ToString();
    }

    private static bool IsRemoved(char character) => char.IsControl(character) && character is not ('\t' or '\n' or '\r');
}

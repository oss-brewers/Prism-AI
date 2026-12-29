using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Text;

/// <summary>The stable codes of token budgeting errors.</summary>
public static class TokenBudgetErrorCodes
{
    /// <summary>The prompt, the history the budget keeps and the question leave no room in the model's context window.</summary>
    public const string ContextTooSmall = "context.too_small";
}

/// <summary>How the input budget of one request is shared out (design document 06, section 12, step 4).</summary>
/// <param name="Input">What the input may take: the window, less the output and the margin.</param>
/// <param name="Prompt">The system prompt, without the knowledge.</param>
/// <param name="History">The history the request keeps: at most 30 % of the input.</param>
/// <param name="Question">The question.</param>
/// <param name="Knowledge">What is left for passages.</param>
public sealed record TokenAllocation(int Input, int Prompt, int History, int Question, int Knowledge);

/// <summary>
/// The token budget of a request to a model: its context window, the output reserved for the answer, and a safety
/// margin of 5 % of the window for an exact counter and 10 % for an approximate one.
/// </summary>
/// <param name="ContextWindow">The most tokens the model reads.</param>
/// <param name="ReservedOutput">The tokens kept for the answer.</param>
/// <param name="Approximate">True when the tokens are counted by an estimate.</param>
public readonly record struct TokenBudget(int ContextWindow, int ReservedOutput, bool Approximate)
{
    /// <summary>The share of the input budget the history may take at most.</summary>
    public const double HistoryShare = 0.30;

    /// <summary>A budget for a counter, which says whether its counts are exact.</summary>
    public static TokenBudget For(int contextWindow, int reservedOutput, ITokenCounter counter)
    {
        ArgumentNullException.ThrowIfNull(counter);
        return new TokenBudget(contextWindow, reservedOutput, counter.IsApproximate);
    }

    /// <summary>The margin kept against miscounting.</summary>
    public int SafetyMargin => (int)Math.Ceiling(ContextWindow * (Approximate ? 0.10 : 0.05));

    /// <summary>What the input may take.</summary>
    public int InputBudget => ContextWindow - ReservedOutput - SafetyMargin;

    /// <summary>
    /// Shares out the input: the prompt and the question in full, the history up to 30 % of the input, and the rest for
    /// knowledge. Fails with <see cref="TokenBudgetErrorCodes.ContextTooSmall"/> when nothing is left for knowledge.
    /// </summary>
    public Result<TokenAllocation> Allocate(int promptTokens, int historyTokens, int questionTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(promptTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(historyTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(questionTokens);
        var input = InputBudget;
        var history = Math.Min((int)Math.Floor(Math.Max(input, 0) * HistoryShare), historyTokens);
        var knowledge = input - promptTokens - history - questionTokens;
        return knowledge < 0
            ? Error.Unprocessable(
                TokenBudgetErrorCodes.ContextTooSmall,
                $"The prompt and the question take {promptTokens + questionTokens} tokens, more than the {Math.Max(input - history, 0)} the model's context window of {ContextWindow} leaves after its answer and margin. Shorten the prompt or choose a model with a larger window.")
            : new TokenAllocation(input, promptTokens, history, questionTokens, knowledge);
    }
}

/// <summary>The history that fits a budget: whole turns, in their order, and what was left out.</summary>
/// <param name="Messages">The messages kept, oldest first.</param>
/// <param name="Tokens">What they take, each with its framing.</param>
/// <param name="DroppedTurns">The turns left out.</param>
/// <param name="DroppedMessages">The messages left out.</param>
public sealed record FittedHistory(IReadOnlyList<ChatMessage> Messages, int Tokens, int DroppedTurns, int DroppedMessages);

/// <summary>The passages that fit a budget, in rank order, and how many were left out.</summary>
/// <typeparam name="T">The passage type.</typeparam>
/// <param name="Passages">The passages kept.</param>
/// <param name="Tokens">What they take.</param>
/// <param name="Dropped">The passages left out.</param>
public sealed record FittedPassages<T>(IReadOnlyList<T> Passages, int Tokens, int Dropped);

/// <summary>Fits history and passages into the allocations of a <see cref="TokenBudget"/>.</summary>
/// <param name="counter">The counter of the model the request is for.</param>
public sealed class MessageFitter(ITokenCounter counter)
{
    /// <summary>
    /// Keeps the most recent whole turns that fit: a turn is a user's message and what answers it, and a turn that does
    /// not fit is left out with every turn before it.
    /// </summary>
    public FittedHistory FitHistory(IReadOnlyList<ChatMessage> history, int budget)
    {
        ArgumentNullException.ThrowIfNull(history);
        var turns = Turns(history);
        var kept = new List<List<ChatMessage>>();
        var tokens = 0;
        for (var index = turns.Count - 1; index >= 0; index--)
        {
            var cost = turns[index].Sum(Cost);
            if (tokens + cost > budget)
            {
                break;
            }

            kept.Insert(0, turns[index]);
            tokens += cost;
        }

        var messages = kept.SelectMany(turn => turn).ToList();
        return new FittedHistory(messages, tokens, turns.Count - kept.Count, history.Count - messages.Count);
    }

    /// <summary>Adds passages in rank order while they fit; the first that does not fit ends the list.</summary>
    public FittedPassages<T> FitPassages<T>(IReadOnlyList<T> passages, Func<T, string> text, int budget)
    {
        ArgumentNullException.ThrowIfNull(passages);
        ArgumentNullException.ThrowIfNull(text);
        var kept = new List<T>();
        var tokens = 0;
        foreach (var passage in passages)
        {
            var cost = counter.Count(text(passage));
            if (tokens + cost > budget)
            {
                break;
            }

            kept.Add(passage);
            tokens += cost;
        }

        return new FittedPassages<T>(kept, tokens, passages.Count - kept.Count);
    }

    /// <summary>What one message of the history takes, with its framing.</summary>
    public int Cost(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return counter.Count(message.Text) + TokenCounterBase.PerMessage;
    }

    private static List<List<ChatMessage>> Turns(IReadOnlyList<ChatMessage> history)
    {
        var turns = new List<List<ChatMessage>>();
        foreach (var message in history)
        {
            if (message.Role == ChatRole.User || turns.Count == 0)
            {
                turns.Add([]);
            }

            turns[^1].Add(message);
        }

        return turns;
    }
}

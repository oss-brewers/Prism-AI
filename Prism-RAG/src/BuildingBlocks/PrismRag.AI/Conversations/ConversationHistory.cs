using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Conversations;

/// <summary>A message of a stored conversation, as the history an agent is given needs it.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said.</param>
/// <param name="Reasoning">The model's reasoning, which is stored and shown but never sent back to a model.</param>
public sealed record HistoryMessage(string Role, string Content, string? Reasoning = null)
{
    /// <summary>The role of a user's message.</summary>
    public const string User = "user";

    /// <summary>The role of an assistant's message.</summary>
    public const string Assistant = "assistant";
}

/// <summary>
/// Reads the messages of a conversation, oldest first, from wherever they are stored: the Conversations module for
/// assistants, and the Agents module for conversational agents (Phase 5).
/// </summary>
public interface IConversationHistoryReader
{
    /// <summary>The conversation's messages, oldest first; none for a conversation that has none or does not exist.</summary>
    Task<IReadOnlyList<HistoryMessage>> ReadAsync(ConversationId conversation, CancellationToken cancellationToken);
}

/// <summary>
/// The history an agent is given (design document 06, section 12, step 4): the most recent whole turns of the stored
/// conversation that fit the history budget, oldest first, with the reasoning left out. The history is the platform's
/// own, never a provider's conversation state; the completion service stores the new messages in its own transaction,
/// so nothing is stored here.
/// </summary>
public sealed class ConversationHistoryProvider : ChatHistoryProvider
{
    private readonly IConversationHistoryReader _reader;
    private readonly ConversationId _conversation;
    private readonly int _budget;
    private readonly Func<string, int> _countTokens;

    /// <summary>Creates the history of a conversation within a budget of tokens.</summary>
    /// <param name="reader">Where the conversation's messages are stored.</param>
    /// <param name="conversation">The conversation.</param>
    /// <param name="budget">The most tokens the history may take.</param>
    /// <param name="countTokens">Counts the tokens of a text with the model's tokenizer.</param>
    public ConversationHistoryProvider(IConversationHistoryReader reader, ConversationId conversation, int budget, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(countTokens);
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        _reader = reader;
        _conversation = conversation;
        _budget = budget;
        _countTokens = countTokens;
    }

    /// <summary>The turns of messages, oldest first, newest first within the budget: a user's message and the answers after it.</summary>
    public static IReadOnlyList<HistoryMessage> Within(IReadOnlyList<HistoryMessage> messages, int budget, Func<string, int> countTokens)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(countTokens);
        var turns = new List<List<HistoryMessage>>();
        foreach (var message in messages)
        {
            if (message.Role == HistoryMessage.User || turns.Count == 0)
            {
                turns.Add([]);
            }

            turns[^1].Add(message);
        }

        var kept = new List<List<HistoryMessage>>();
        var used = 0;
        for (var index = turns.Count - 1; index >= 0; index--)
        {
            var cost = turns[index].Sum(message => countTokens(message.Content));
            if (used + cost > budget)
            {
                break;
            }

            used += cost;
            kept.Add(turns[index]);
        }

        kept.Reverse();
        return [.. kept.SelectMany(turn => turn)];
    }

    /// <inheritdoc />
    protected override async ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var messages = await _reader.ReadAsync(_conversation, cancellationToken).ConfigureAwait(false);
        return [.. Within(messages, _budget, _countTokens)
            .Select(message => new ChatMessage(message.Role == HistoryMessage.User ? ChatRole.User : ChatRole.Assistant, message.Content))];
    }

    /// <inheritdoc />
    protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken cancellationToken = default) => default;
}

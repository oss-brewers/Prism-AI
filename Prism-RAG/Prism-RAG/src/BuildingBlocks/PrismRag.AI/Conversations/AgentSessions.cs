using System.Text.Json;

namespace PrismRag.AI.Conversations;

/// <summary>
/// The sessions of agents, which the Agents module keeps (table <c>agent_sessions</c>): the messages of a session, for
/// the history an agent node is given with <see cref="ConversationHistoryProvider.Within"/>, and the framework's
/// serialized session state, which an agent node reads before it runs and saves after.
/// </summary>
public interface IAgentSessionStore
{
    /// <summary>The session's messages, oldest first; none for a session that has none or does not exist.</summary>
    Task<IReadOnlyList<HistoryMessage>> ReadHistoryAsync(Guid session, CancellationToken cancellationToken);

    /// <summary>The framework's session state an agent node saved under a key, or null.</summary>
    Task<JsonElement?> GetStateAsync(Guid session, string key, CancellationToken cancellationToken);

    /// <summary>Saves the framework's session state of an agent node under a key.</summary>
    Task SaveStateAsync(Guid session, string key, JsonElement state, CancellationToken cancellationToken);
}

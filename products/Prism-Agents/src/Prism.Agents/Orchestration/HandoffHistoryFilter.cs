using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;

namespace Prism.Agents.Orchestration;

/// <summary>What an agent sees of the conversation in a session where a handoff happened (design 04, section 10.3): every message, and of the
/// tool calls what its definition's <see cref="AgentDefinition.HandoffHistory"/> says. A call left out is left out with its result, so the
/// history the model reads stays well formed. A session with no handoff is read as it is. Nothing stored changes: the filter applies to what
/// the step's agent is given.</summary>
internal static class HandoffHistoryFilter
{
    /// <summary>The filter of an agent, or null when it sees every call.</summary>
    /// <param name="agent">The agent that reads the history.</param>
    /// <returns>The filter.</returns>
    public static Func<IReadOnlyList<StoredMessage>, IReadOnlyList<ChatMessage>, IReadOnlyList<ChatMessage>>? For(AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return agent.HandoffHistory == HandoffHistory.KeepAll ? null : (stored, messages) => Apply(agent, stored, messages);
    }

    /// <summary>Applies an agent's filter.</summary>
    /// <param name="agent">The agent that reads the history.</param>
    /// <param name="stored">The stored messages, as read.</param>
    /// <param name="messages">The same messages, decoded, in the same order.</param>
    /// <returns>The messages the agent is given.</returns>
    public static IReadOnlyList<ChatMessage> Apply(AgentDefinition agent, IReadOnlyList<StoredMessage> stored, IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(messages);
        var calls = messages.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).ToList();
        if (agent.HandoffHistory == HandoffHistory.KeepAll || !calls.Any(IsHandoff))
        {
            return messages;
        }

        var dropped = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < messages.Count; i++)
        {
            var other = agent.HandoffHistory == HandoffHistory.DropOtherAgentsToolCalls && i < stored.Count
                && stored[i].AuthorAgent is { Length: > 0 } author && !string.Equals(author, agent.Name, StringComparison.Ordinal);
            foreach (var call in messages[i].Contents.OfType<FunctionCallContent>().Where(c => other || IsHandoff(c)))
            {
                dropped.Add(call.CallId);
            }
        }

        var kept = new List<ChatMessage>(messages.Count);
        foreach (var message in messages)
        {
            var contents = message.Contents.Where(c => c switch
            {
                FunctionCallContent call => !dropped.Contains(call.CallId),
                FunctionResultContent result => !dropped.Contains(result.CallId),
                _ => true,
            }).ToList();
            if (contents.Count == message.Contents.Count)
            {
                kept.Add(message);
            }
            else if (contents.Count > 0)
            {
                var copy = message.Clone();
                copy.Contents = contents;
                kept.Add(copy);
            }
        }

        return kept;
    }

    private static bool IsHandoff(FunctionCallContent call) => call.Name.StartsWith(OrchestrationTools.HandoffPrefix, StringComparison.Ordinal);
}

/// <summary>Ends a run whose agents hand the conversation back and forth (design 04, sections 6 and 10.3; AGT-15): when the run's last
/// <see cref="RunLimits.RepeatedCallLimit"/> tool calls are handoffs between the same two agents and nothing else, the run ends with
/// <see cref="RunEndReason.LoopDetected"/> before it asks the model again. A ping-pong is not caught by the repeated-call check of
/// <see cref="LoopDetector"/>, since each agent calls another tool.</summary>
internal static class HandoffLoop
{
    /// <summary>The end of a run whose last calls bounce between two agents, or null.</summary>
    /// <param name="history">The session's messages, in order.</param>
    /// <param name="run">The run.</param>
    /// <param name="limit">The run's <see cref="RunLimits.RepeatedCallLimit"/>.</param>
    /// <returns>The completion, or null.</returns>
    public static RunCompletion? Check(IReadOnlyList<StoredMessage> history, RunId run, int limit)
    {
        ArgumentNullException.ThrowIfNull(history);
        var targets = new List<string>();
        for (var i = history.Count - 1; i >= 0 && targets.Count < limit; i--)
        {
            var message = history[i];
            if (message.Run != run || message.Step is null || !string.Equals(message.Role, ChatRole.Assistant.Value, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var call in message.ToChatMessage().Contents.OfType<FunctionCallContent>().Reverse())
            {
                if (!call.Name.StartsWith(OrchestrationTools.HandoffPrefix, StringComparison.Ordinal))
                {
                    return null;
                }

                targets.Add(call.Name[OrchestrationTools.HandoffPrefix.Length..]);
                if (targets.Count >= limit)
                {
                    break;
                }
            }
        }

        if (targets.Count < Math.Max(limit, 2) || targets.Distinct(StringComparer.Ordinal).Count() != 2 || targets.Where((t, i) => i > 0 && t == targets[i - 1]).Any())
        {
            return null;
        }

        return RunBudget.Failed(RunEndReason.LoopDetected, AgentErrorCodes.RunLoopDetected, string.Create(CultureInfo.InvariantCulture,
            $"The agents '{targets[0]}' and '{targets[1]}' handed the conversation to each other {targets.Count} times in a row (RepeatedCallLimit {limit})."));
    }
}

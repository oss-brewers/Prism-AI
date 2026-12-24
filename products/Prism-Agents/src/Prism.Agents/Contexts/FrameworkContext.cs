#pragma warning disable MAAI001 // The constructors of the framework's provider contexts are marked for evaluation; this file is the one place that calls them.

using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Prism.Agents.Contexts;

/// <summary>The one adapter of the framework's provider contexts (design 07, section 4): their constructors are marked for evaluation in Agent
/// Framework 1.29, so a change to them in a later version changes this file and nothing else.</summary>
internal static class FrameworkContext
{
    /// <summary>The context a provider is asked for context with.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="session">The session.</param>
    /// <param name="context">The context so far.</param>
    /// <returns>The invocation.</returns>
    public static AIContextProvider.InvokingContext Invoking(AIAgent agent, AgentSession? session, AIContext context) => new(agent, session, context);

    /// <summary>The context a provider is told what was said with.</summary>
    /// <param name="agent">The agent.</param>
    /// <param name="session">The session.</param>
    /// <param name="request">The request messages.</param>
    /// <param name="response">The response messages.</param>
    /// <returns>The invocation.</returns>
    public static AIContextProvider.InvokedContext Invoked(AIAgent agent, AgentSession? session, IEnumerable<ChatMessage> request, IEnumerable<ChatMessage> response) =>
        new(agent, session, request, response);
}

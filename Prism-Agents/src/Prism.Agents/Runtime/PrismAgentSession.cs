using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Runtime;

/// <summary>The session of a run as a step's inner agent needs it (design 04, sections 1 and 5.2): who the run is, and the conversation so
/// far. Each step gives the framework's agent a new session of its own, with the session's messages as its history: the history the model
/// sees is what the stores hold, never what a process remembers, so that a step is the same on every instance and after a restart (B4: a run
/// with no new message continues from its history, which may end with tool results).</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Session">The session.</param>
/// <param name="User">The user the run acts for.</param>
/// <param name="Agent">The agent.</param>
/// <remarks>The <c>AgentSession</c> that a <c>PrismAgent</c> hands a framework caller (design 04, section 3.1) joins with WP-1.12, and the
/// history provider over the session store with WP-5.1.</remarks>
internal sealed record PrismAgentSession(TenantId Tenant, RunId Run, SessionId Session, UserId? User, string Agent)
{
    /// <summary>The session of a run.</summary>
    /// <param name="run">The run's record.</param>
    /// <returns>The session.</returns>
    public static PrismAgentSession Of(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return new PrismAgentSession(run.Tenant, run.Id, run.Session, run.User, run.ActiveAgent ?? run.AgentName);
    }

    /// <summary>The conversation so far, in order, as the session store keeps it: with the run and the step of each message, which the loop
    /// detector reads (design 04, section 6).</summary>
    /// <param name="sessions">The session store.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The messages.</returns>
    public async ValueTask<List<StoredMessage>> ReadStoredAsync(ISessionStore sessions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        var history = new List<StoredMessage>();
        await foreach (var message in sessions.ReadMessagesAsync(Tenant, Session, MessageRange.All, ct))
        {
            history.Add(message);
        }

        return history;
    }

    /// <summary>A new framework session for the step's agent, holding the conversation given.</summary>
    /// <param name="agent">The step's agent.</param>
    /// <param name="history">The conversation so far, as the session store keeps it.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The framework's session.</returns>
    public static async ValueTask<AgentSession> CreateInnerAsync(AIAgent agent, IEnumerable<StoredMessage> history, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(history);
        var session = await agent.CreateSessionAsync(ct);
        session.SetInMemoryChatHistory([.. history.Select(m => m.ToChatMessage())]);
        return session;
    }
}

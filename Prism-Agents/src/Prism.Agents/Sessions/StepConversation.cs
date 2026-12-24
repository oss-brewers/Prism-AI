using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Contexts;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Sessions;

/// <summary>What a step's agent is given of the conversation (design 07, sections 2 and 4): the history provider over the session store, whose
/// new messages wait in the step's commit buffer; the agent's context providers, each wrapped in its journal; and the framework session that the
/// providers keep their state in, restored from the session's stored state and stored again with the step's commit. When the run has ended, the
/// providers are told what was said. It lives for one segment of one step.</summary>
internal sealed class StepConversation
{
    private readonly StepCommitBuffer _buffer;
    private readonly StepContextJournal? _context;
    private readonly JsonElement? _storedState;
    private readonly ILogger _logger;
    private AIAgent? _agent;
    private AgentSession? _session;

    private StepConversation(StepCommitBuffer buffer, StoredChatHistoryProvider history, StepContextJournal? context, JsonElement? storedState, ILogger logger)
    {
        _buffer = buffer;
        History = history;
        _context = context;
        _storedState = storedState;
        _logger = logger;
    }

    /// <summary>The history provider of the step.</summary>
    public StoredChatHistoryProvider History { get; }

    /// <summary>The agent's context providers, wrapped in their journal; none for an agent without.</summary>
    public IReadOnlyList<AIContextProvider> ContextProviders => _context?.Providers ?? [];

    /// <summary>The session's state after the step, as the framework serialises it, for the step's commit; none for an agent without context
    /// providers, whose session keeps no state.</summary>
    public JsonElement? SessionState { get; private set; }

    /// <summary>Opens the conversation of a step: reads the run's context items and the session's state for an agent with context providers.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="sessions">The session store.</param>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="step">The step.</param>
    /// <param name="history">The session's messages as the segment read them.</param>
    /// <param name="context">The run's chain context.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <returns>The conversation.</returns>
    public static async ValueTask<StepConversation> OpenAsync(IServiceProvider services, ISessionStore sessions, RunRecord run, AgentDefinition agent, int step,
        IReadOnlyList<StoredMessage> history, RunModelContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(run);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<StepConversation>() ?? (ILogger)NullLogger.Instance;
        var buffer = new StepCommitBuffer();
        // In a session where a handoff happened, the agent sees the calls its definition's handoff filter lets it see (WP-7.3).
        var provider = new StoredChatHistoryProvider(sessions, buffer, run.Tenant, run.Session, history) { Filter = Orchestration.HandoffHistoryFilter.For(agent) };
        var journal = await StepContextJournal.OpenAsync(services, run, agent, step, history, context, ct);
        var state = journal is null ? null : (await sessions.GetAsync(run.Tenant, run.Session, ct))?.State;
        return new StepConversation(buffer, provider, journal, state, logger);
    }

    /// <summary>The framework session of the step's agent: restored from the session's stored state, so that the providers find what they kept.</summary>
    /// <param name="agent">The step's agent.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The session.</returns>
    public async ValueTask<AgentSession> CreateSessionAsync(AIAgent agent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(agent);
        _agent = agent;
        AgentSession? session = null;
        if (_storedState is { ValueKind: JsonValueKind.Object } state)
        {
            try
            {
                session = await agent.DeserializeSessionAsync(state, cancellationToken: ct);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                _logger.LogWarning(exception, "The stored state of the session could not be read by the agent {Agent}; the step starts from an empty state.", agent.Name);
            }
        }

        _session = session ?? await agent.CreateSessionAsync(ct);
        return _session;
    }

    /// <summary>The messages the step commits: what the history provider handed over, which is the step's answer and its tool results. The
    /// session's state is serialised for the commit at the same time.</summary>
    /// <param name="answered">What the agent's run returned, used only where the history provider was not told of the run.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The messages.</returns>
    public async ValueTask<IReadOnlyList<ChatMessage>> CommittedAsync(IReadOnlyList<ChatMessage> answered, CancellationToken ct)
    {
        if (_context is not null && _agent is not null && _session is not null)
        {
            SessionState = await _agent.SerializeSessionAsync(_session, cancellationToken: ct);
        }

        var handed = _buffer.Messages;
        return handed.Count > 0 || answered.Count == 0 ? handed : answered;
    }

    /// <summary>After the step's commit: when the run has completed, tells each context provider what the run said, once (design 07, section 4).</summary>
    /// <param name="outcome">The step's outcome.</param>
    /// <param name="produced">What the step committed.</param>
    /// <param name="ct">Cancels the calls.</param>
    /// <returns>A task that completes when the providers have been told.</returns>
    public async ValueTask EndedAsync(StepOutcome outcome, IReadOnlyList<ChatMessage> produced, CancellationToken ct)
    {
        if (_context is not null && _agent is not null && _session is not null && outcome is StepOutcome.Finished { Completion.Status: RunStatus.Completed })
        {
            await _context.ForwardRunEndAsync(_agent, _session, produced, ct);
        }
    }
}

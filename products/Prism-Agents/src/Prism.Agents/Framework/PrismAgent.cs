using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Approvals;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Framework;

/// <summary>An agent of Prism-Agents as an Agent Framework <see cref="AIAgent"/> (design 04, section 3.1; PLT-1): it runs wherever the framework
/// takes an agent (a run, a streaming run, a function of another agent, a participant of a framework workflow), and each run it is given is a
/// governed run of <see cref="IAgentRunner"/>, with its admission, limits, journal and events. A run that rests is expressed in the framework's
/// own terms: completed, the answer and its usage; waiting for approval, one <see cref="ToolApprovalRequestContent"/> for each call that waits,
/// answered by the next run on the same session with the matching <see cref="ToolApprovalResponseContent"/>s; waiting for input, the question as
/// text and the request in <c>AdditionalProperties["prism.pending_request"]</c>, answered by the next run's message; failed or cancelled,
/// <see cref="AgentRunFailedException"/> with the run and its error. Registered as a keyed <see cref="AIAgent"/> under the agent's name.</summary>
public sealed class PrismAgent : AIAgent
{
    /// <summary>The key of the request a response waits on, in its <c>AdditionalProperties</c>.</summary>
    public const string PendingRequestProperty = "prism.pending_request";

    private static readonly AIAgentMetadata Metadata = new("prism-agents");
    private readonly IServiceProvider _services;
    private readonly string _agent;
    private readonly string? _version;

    /// <summary>An agent of the host's catalogue, by name.</summary>
    /// <param name="services">The host's services, with Prism-Agents added.</param>
    /// <param name="agent">The agent's name.</param>
    /// <param name="version">The version every run uses; the current one when null.</param>
    public PrismAgent(IServiceProvider services, string agent, string? version = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        _agent = agent;
        _version = version;
    }

    /// <inheritdoc />
    public override string? Name => _agent;

    /// <inheritdoc />
    public override string? Description => Registered?.Definition.Description;

    /// <inheritdoc />
    protected override string? IdCore => "prism:" + _agent;

    private AgentDescriptor? Registered => _services.GetRequiredService<IAgentCatalog>().Registered.FirstOrDefault(a => string.Equals(a.Name, _agent, StringComparison.Ordinal)
        && (_version is null || string.Equals(a.Version, _version, StringComparison.Ordinal)));

    private IRunHost Host => _services.GetRequiredService<IRunHost>();

    // Whether the caller answers the framework's approval content itself: always with a host that keeps no queue, and with one that does only
    // where Prism:Agents:Approvals:AllowCallerDecisions is set (WP-4.8).
    private bool CallerDecides => !Host.Descriptor.Capabilities.HasFlag(RunHostCapabilities.ApprovalQueue)
        || _services.GetService<IOptions<PrismAgentsOptions>>()?.Value.Approvals.AllowCallerDecisions == true;

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is null && serviceType == typeof(AgentDefinition))
        {
            return Registered?.Definition;
        }

        return serviceKey is null && serviceType == typeof(AIAgentMetadata) ? Metadata : base.GetService(serviceType, serviceKey);
    }

    /// <inheritdoc />
    protected override async ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken) =>
        new PrismAgentSession(SessionId.New(_services.GetRequiredService<TimeProvider>()), await ResolveAsync(null, cancellationToken));

    /// <inheritdoc />
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default) =>
        session is PrismAgentSession prism
            ? ValueTask.FromResult(prism.Serialize())
            : throw new ArgumentException($"A {nameof(PrismAgent)} serialises its own sessions only.", nameof(session));

    /// <inheritdoc />
    protected override async ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        var session = PrismAgentSession.Deserialize(serializedState);
        if (await ResolveAsync(null, cancellationToken) is { } current && session.Tenant is { } owner && owner != current)
        {
            throw ForeignSession();
        }

        return session;
    }

    /// <inheritdoc />
    protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var (prism, request, input) = await PrepareAsync(messages, session, options, cancellationToken);
        RunHandle handle;
        long after = 0;
        if (prism.WaitingRun is { } waiting)
        {
            handle = await _services.GetRequiredService<IAgentRunner>().AttachAsync(prism.Tenant!.Value, waiting, cancellationToken);
            after = prism.LastSequence;
            if (!await AnswerAsync(prism, handle, input, request, cancellationToken))
            {
                return Waiting(prism, waiting, new Dictionary<string, string?>(), prism.Pending, await CallsAsync(prism.Tenant!.Value, waiting, prism.Pending, cancellationToken));
            }
        }
        else
        {
            handle = await _services.GetRequiredService<IAgentRunner>().StartAsync(Request(prism, input, request), cancellationToken);
        }

        var questions = new Dictionary<string, string?>(StringComparer.Ordinal);
        await foreach (var e in Host.ReadEventsAsync(handle.Tenant, handle.Id, after, follow: true, cancellationToken))
        {
            after = Math.Max(after, e.Sequence);
            if (e.Event.Run != handle.Id)
            {
                // An event of a run that this run started (WP-7.1): the tree's history, not this agent's response.
                continue;
            }

            if (e.Event is RunEndedEvent)
            {
                break;
            }

            if (e.Event is InputRequestedEvent asked)
            {
                questions[asked.RequestId] = asked.Question;
            }

            if (e.Event is ApprovalRequestedEvent or InputRequestedEvent && await RestingAsync(handle, cancellationToken) is { } state)
            {
                prism.LastSequence = state.LastSequence;
                return Waiting(prism, handle.Id, questions, state.Pending, await CallsAsync(handle.Tenant, handle.Id, state.Pending, cancellationToken));
            }
        }

        var result = await handle.WaitAsync(cancellationToken);
        prism.WaitingRun = null;
        prism.Pending = [];
        if (result.Status != RunStatus.Completed)
        {
            throw Failed(result.Run, result.Error);
        }

        return new AgentResponse([.. result.Messages])
        {
            AgentId = Id,
            ResponseId = result.Run.Value,
            Usage = Usage(result.Usage),
            FinishReason = ChatFinishReason.Stop,
        };
    }

    /// <inheritdoc />
    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null,
        AgentRunOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (prism, request, input) = await PrepareAsync(messages, session, options, cancellationToken);
        IAsyncEnumerable<RunEvent> events;
        if (prism.WaitingRun is { } waiting)
        {
            var handle = await _services.GetRequiredService<IAgentRunner>().AttachAsync(prism.Tenant!.Value, waiting, cancellationToken);

            // The in-process host is followed before the answer is given, so that no delta of the step the answer resumes is missed (design 04,
            // section 7.2): a delta is not stored, and a reader that subscribed after the answer could lose the first of them.
            var followed = Host is Hosting.InProcess.InProcessRunHost inProcess ? inProcess.FollowFrom(prism.Tenant!.Value, waiting, prism.LastSequence, cancellationToken) : null;
            bool answered;
            try
            {
                answered = await AnswerAsync(prism, handle, input, request, cancellationToken);
            }
            catch
            {
                followed?.Leave();
                throw;
            }

            if (!answered)
            {
                followed?.Leave();
                foreach (var update in Waiting(prism, waiting, new Dictionary<string, string?>(), prism.Pending,
                             await CallsAsync(prism.Tenant!.Value, waiting, prism.Pending, cancellationToken)).ToAgentResponseUpdates())
                {
                    yield return update;
                }

                yield break;
            }

            events = followed is { Events: var live } ? OwnEventsAsync(live, waiting, cancellationToken) : handle.ReadEventsAsync(prism.LastSequence, cancellationToken);
        }
        else
        {
            // The runner follows the run before it starts it, so that no delta of the first step is missed (design 04, section 7.2).
            events = _services.GetRequiredService<IAgentRunner>().RunStreamingAsync(Request(prism, input, request), cancellationToken);
        }

        var streamed = new HashSet<int>();
        var questions = new Dictionary<string, string?>(StringComparer.Ordinal);
        await foreach (var e in events.WithCancellation(cancellationToken))
        {
            var run = e.Run;
            prism.LastSequence = Math.Max(prism.LastSequence, e.Sequence);
            switch (e)
            {
                case ContentDeltaEvent delta:
                    streamed.Add(delta.Step ?? -1);
                    yield return Update(run, delta.Step, ChatRole.Assistant, [new TextContent(delta.Text)]);
                    break;
                case ReasoningDeltaEvent reasoning:
                    yield return Update(run, reasoning.Step, ChatRole.Assistant, [new TextReasoningContent(reasoning.Text)]);
                    break;
                case StepCompletedEvent completed when completed.Step is { } step:
                    // Calls and results are not in events (only their identifiers and hashes); the step's committed messages hold them.
                    await foreach (var message in StepMessagesAsync(prism, run, step, cancellationToken))
                    {
                        var contents = message.Contents.Where(c => c is not TextContent and not TextReasoningContent || !streamed.Contains(step)).ToList();
                        if (contents.Count > 0)
                        {
                            yield return Update(run, step, message.Role, contents);
                        }
                    }

                    break;
                case ApprovalRequestedEvent or InputRequestedEvent:
                    if (e is InputRequestedEvent asked)
                    {
                        questions[asked.RequestId] = asked.Question;
                    }

                    if (await RestingAsync(Host, prism.Tenant!.Value, run, cancellationToken) is { } state)
                    {
                        prism.LastSequence = state.LastSequence;
                        foreach (var update in Waiting(prism, run, questions, state.Pending, await CallsAsync(prism.Tenant!.Value, run, state.Pending, cancellationToken))
                                     .ToAgentResponseUpdates())
                        {
                            yield return update;
                        }

                        yield break;
                    }

                    break;
                case RunEndedEvent ended:
                    prism.WaitingRun = null;
                    prism.Pending = [];
                    if (ended.Status != RunStatus.Completed)
                    {
                        throw Failed(run, ended.Error);
                    }

                    var last = Update(run, null, ChatRole.Assistant, [new UsageContent(Usage(ended.Usage))]);
                    last.FinishReason = ChatFinishReason.Stop;
                    yield return last;
                    yield break;
            }
        }
    }

    internal static UsageDetails Usage(UsageTotals usage) => new()
    {
        InputTokenCount = usage.InputTokens,
        OutputTokenCount = usage.OutputTokens,
        TotalTokenCount = usage.TotalTokens,
        CachedInputTokenCount = usage.CachedTokens,
        ReasoningTokenCount = usage.ReasoningTokens,
    };

    private static AgentException ForeignSession() =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.AuthForbidden, "The session belongs to another tenant; a session is used in its own tenant only."));

    private static AgentRunFailedException Failed(RunId run, AgentError? error) =>
        new(run, error ?? AgentErrorCatalogue.Create(AgentErrorCodes.Unexpected, $"The run '{run}' did not complete."));

    private AgentResponseUpdate Update(RunId run, int? step, ChatRole role, IList<AIContent> contents) => new(role, contents)
    {
        AgentId = Id,
        AuthorName = _agent,
        ResponseId = run.Value,
        MessageId = step is { } s ? $"{run}/{s}" : run.Value,
    };

    private async ValueTask<TenantId?> ResolveAsync(System.Security.Claims.ClaimsPrincipal? caller, CancellationToken ct) =>
        await _services.GetRequiredService<ITenantResolver>().ResolveAsync(new TenantResolutionContext(caller, _services), ct);

    // The session, bound to the caller's tenant; the options; and the input.
    private async ValueTask<(PrismAgentSession Session, PrismRunOptions Request, List<ChatMessage> Input)> PrepareAsync(IEnumerable<ChatMessage> messages,
        AgentSession? session, AgentRunOptions? options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var prism = session switch
        {
            null => (PrismAgentSession)await CreateSessionAsync(ct),
            PrismAgentSession own => own,
            _ => throw new ArgumentException($"A {nameof(PrismAgent)} runs on its own sessions: create one with CreateSessionAsync.", nameof(session)),
        };
        var request = options as PrismRunOptions ?? new PrismRunOptions();
        var tenant = await ResolveAsync(request.Caller, ct);
        if (tenant is { } resolved && prism.Tenant is { } owner && owner != resolved)
        {
            throw ForeignSession();
        }

        prism.Tenant ??= tenant ?? throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved,
            "The tenant of the call could not be resolved. Pass the caller in PrismRunOptions.Caller, or make the host single-tenant."));
        return (prism, request, [.. messages]);
    }

    private RunRequest Request(PrismAgentSession session, List<ChatMessage> input, PrismRunOptions options) => new()
    {
        Agent = _agent,
        AgentVersion = _version,
        Input = input,
        Session = session.Session,
        Caller = options.Caller,
        IdempotencyKey = options.IdempotencyKey,
        User = options.User,
        Parameters = options.Parameters,
        Limits = options.Limits,
    };

    // Applies the answers in the input to the requests the resting run waits for: an approval response per approval, through the run host as a
    // decision of the caller (design 08, section 4.7); the user's text for a question. A host with an approval queue takes decisions from its
    // queue, not from the caller (HIL-9). Whether any request was answered.
    private async ValueTask<bool> AnswerAsync(PrismAgentSession session, RunHandle handle, List<ChatMessage> input, PrismRunOptions options, CancellationToken ct)
    {
        var actor = Tenancy.TenantAdministration.Actor(options.Caller);
        var responses = input.SelectMany(m => m.Contents).OfType<ToolApprovalResponseContent>().ToList();
        var text = string.Concat(input.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        var callerDecides = CallerDecides;
        var answered = false;
        foreach (var pending in session.Pending)
        {
            if (pending.Kind == PendingRequestKind.Approval)
            {
                if (callerDecides && responses.FirstOrDefault(r => string.Equals(r.RequestId, pending.RequestId, StringComparison.Ordinal)) is { } response)
                {
                    // The decider's groups are the caller's roles, and a caller that is not named holds none: a group assignee is never
                    // taken on the word of an answer alone (design 08, section 4.3; WP-9.4, finding R-5).
                    IReadOnlyList<string> groups = options.Caller is { } caller ? ApprovalQueue.Groups(caller) : [];
                    await handle.DecideAsync(pending.RequestId, response.Approved ? ApprovalOutcome.Approve(actor, response.Reason) : ApprovalOutcome.Reject(actor, response.Reason), groups, ct);
                    answered = true;
                }
            }
            else if (text.Length > 0)
            {
                await handle.AnswerAsync(pending.RequestId, JsonSerializer.SerializeToElement(text, AIJsonUtilities.DefaultOptions.GetTypeInfo<string>()), actor, ct);
                answered = true;
            }
        }

        return answered;
    }

    // A run's own events from a host's stream; those of the runs it starts are its tree's (WP-7.1).
    private static async IAsyncEnumerable<RunEvent> OwnEventsAsync(IAsyncEnumerable<RunHostEvent> events, RunId run, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var e in events.WithCancellation(ct))
        {
            if (e.Event.Run == run)
            {
                yield return e.Event;
            }
        }
    }

    private ValueTask<RunHostState?> RestingAsync(RunHandle handle, CancellationToken ct) => RestingAsync(Host, handle.Tenant, handle.Id, ct);

    // After a request event: the host's state once it has parked the run on every request of the step; null when the run went on (another party
    // answered) or ended.
    private static async ValueTask<RunHostState?> RestingAsync(IRunHost host, TenantId tenant, RunId run, CancellationToken ct)
    {
        for (var i = 0; i < 2_000; i++)
        {
            var state = await host.GetStateAsync(tenant, run, ct);
            switch (state?.Status)
            {
                case RunStatus.WaitingForApproval or RunStatus.WaitingForInput when state.Pending.Count > 0:
                    return state;
                case null or RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled or RunStatus.Suspended:
                    return null;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(5), ct);
        }

        return null;
    }

    // The calls that wait, as the framework's function calls, from the journal (ADR-017: the arguments are kept exact until the call has run).
    private async ValueTask<Dictionary<string, FunctionCallContent>> CallsAsync(TenantId tenant, RunId run, IReadOnlyList<PendingRequest> pending, CancellationToken ct)
    {
        var calls = new Dictionary<string, FunctionCallContent>(StringComparer.Ordinal);
        var journal = _services.GetRequiredService<IStepJournal>();
        foreach (var step in pending.Where(p => p.Kind == PendingRequestKind.Approval).GroupBy(p => p.Step))
        {
            var record = (await journal.ReadAsync(tenant, run, step.Key, ct)).Step;
            foreach (var request in step)
            {
                if (record?.Calls.FirstOrDefault(c => string.Equals(c.CallId, request.CallId, StringComparison.Ordinal)) is { } call)
                {
                    calls[request.RequestId] = new FunctionCallContent(call.CallId, call.Tool,
                        JsonSerializer.Deserialize(call.Arguments, AIJsonUtilities.DefaultOptions.GetTypeInfo<Dictionary<string, object?>>()));
                }
            }
        }

        return calls;
    }

    private AgentResponse Waiting(PrismAgentSession session, RunId run, IReadOnlyDictionary<string, string?> questions, IReadOnlyList<PendingRequest> pending,
        Dictionary<string, FunctionCallContent> calls)
    {
        session.WaitingRun = run;
        session.Pending = pending;
        var callerDecides = CallerDecides;
        var contents = new List<AIContent>();
        foreach (var request in pending)
        {
            if (request.Kind == PendingRequestKind.Approval && callerDecides && calls.TryGetValue(request.RequestId, out var call))
            {
                contents.Add(new ToolApprovalRequestContent(request.RequestId, call));
            }
            else
            {
                contents.Add(new TextContent(request.Kind == PendingRequestKind.Input
                    ? questions.GetValueOrDefault(request.RequestId) ?? "The run waits for an answer."
                    : $"The run waits for the approval of the call to '{request.Tool}'.")
                {
                    AdditionalProperties = new AdditionalPropertiesDictionary { [PendingRequestProperty] = request.RequestId },
                });
            }
        }

        var message = new ChatMessage(ChatRole.Assistant, contents) { AuthorName = _agent, MessageId = run.Value };
        return new AgentResponse(message)
        {
            AgentId = Id,
            ResponseId = run.Value,
            AdditionalProperties = new AdditionalPropertiesDictionary { [PendingRequestProperty] = pending.Count == 1 ? pending[0].RequestId : string.Join(',', pending.Select(p => p.RequestId)) },
        };
    }

    private async IAsyncEnumerable<ChatMessage> StepMessagesAsync(PrismAgentSession session, RunId run, int step, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var message in _services.GetRequiredService<ISessionStore>().ReadMessagesAsync(session.Tenant!.Value, session.Session, MessageRange.All, ct))
        {
            if (message.Run == run && message.Step == step)
            {
                yield return message.ToChatMessage();
            }
        }
    }
}

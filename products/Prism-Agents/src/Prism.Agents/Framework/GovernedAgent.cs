using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Framework;

/// <summary>An agent that already exists, governed by Prism-Agents (design 04, section 3.2; PLT-9): each run of it is a run of Prism-Agents, with
/// its tenant, its admission under the quota on concurrent runs, its run record, its time limit and cancellation, and its journal. For a
/// <see cref="ChatClientAgent"/> the framework's function-invocation middleware adds the tool controls (the tenant's tool policy, a risk class
/// for every tool, a timeout for each call, each call recorded) and the step limit, counted in rounds of tool calls. The agent's own loop runs in
/// one piece, so a governed run is journalled as one step, written when the run ends: the response, its calls with their outcomes, the usage
/// the response reports, and the end. A run that does not complete throws <see cref="AgentRunFailedException"/>.</summary>
internal sealed class GovernedAgent : DelegatingAIAgent
{
    /// <summary>The key of the session of the session store in the framework session's state bag.</summary>
    public const string SessionKey = "prism.session";

    private static readonly AsyncLocal<GovernedRun?> Current = new();
    private readonly IServiceProvider _services;
    private readonly GovernedAgentOptions _options;
    private readonly bool _chatClient;
    private readonly string _name;

    public GovernedAgent(AIAgent inner, IServiceProvider services, GovernedAgentOptions options, bool chatClient)
        : base(inner)
    {
        _services = services;
        _options = options;
        _chatClient = chatClient;
        _name = options.Name ?? inner.Name ?? throw new ArgumentException("A governed agent has a name: set GovernedAgentOptions.Name.", nameof(options));
    }

    public override string? Name => _name;

    /// <summary>The function-invocation middleware of a governed <see cref="ChatClientAgent"/>: the tool controls of the run in progress.</summary>
    public static async ValueTask<object?> InvokeAsync(AIAgent agent, FunctionInvocationContext context, Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next,
        CancellationToken ct) =>
        Current.Value is { } run ? await run.InvokeAsync(context, next, ct) : await next(context, ct);

    protected override async Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var input = messages.ToList();
        using var run = await AdmitAsync(input, session, options, cancellationToken);
        AgentResponse response;
        try
        {
            Current.Value = run;
            response = await InnerAgent.RunAsync(input, session, Inner(options), run.Token);
        }
        catch (Exception exception)
        {
            throw await run.FailAsync(exception, cancellationToken);
        }
        finally
        {
            Current.Value = null;
        }

        await run.CompleteAsync(response);
        return response;
    }

    protected override async IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null,
        AgentRunOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var input = messages.ToList();
        using var run = await AdmitAsync(input, session, options, cancellationToken);
        var updates = new List<AgentResponseUpdate>();
        await using var stream = InnerAgent.RunStreamingAsync(input, session, Inner(options), run.Token).GetAsyncEnumerator(run.Token);
        while (true)
        {
            // The run is made current for each step of the inner stream, which is where the inner agent invokes its tools.
            Current.Value = run;
            var (more, failure) = await MoveAsync(stream);
            Current.Value = null;
            if (failure is not null)
            {
                throw await run.FailAsync(failure, cancellationToken);
            }

            if (!more)
            {
                break;
            }

            updates.Add(stream.Current);
            yield return stream.Current;
        }

        await run.CompleteAsync(updates.ToAgentResponse());
    }

    private static async ValueTask<(bool More, Exception? Failure)> MoveAsync(IAsyncEnumerator<AgentResponseUpdate> stream)
    {
        try
        {
            return (await stream.MoveNextAsync(), null);
        }
        catch (Exception exception)
        {
            return (false, exception);
        }
    }

    // A ChatClientAgent is given its own run options, so that the function-invocation middleware applies; another agent is given the caller's.
    private AgentRunOptions? Inner(AgentRunOptions? options) => _chatClient && options is not ChatClientAgentRunOptions
        ? new ChatClientAgentRunOptions { ResponseFormat = options?.ResponseFormat, AdditionalProperties = options?.AdditionalProperties }
        : options;

    // Admission (design 04, section 4, as far as an agent without a definition has it): the tenant, active; the run, its session and its input,
    // under the quota on concurrent runs; the run made running.
    private async ValueTask<GovernedRun> AdmitAsync(List<ChatMessage> input, AgentSession? session, AgentRunOptions? options, CancellationToken ct)
    {
        var request = options as PrismRunOptions;
        var time = _services.GetRequiredService<TimeProvider>();
        var tenant = await _services.GetRequiredService<ITenantResolver>().ResolveAsync(new TenantResolutionContext(request?.Caller, _services), ct)
            ?? throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved,
                "The tenant of the call could not be resolved. Pass the caller in PrismRunOptions.Caller, or make the host single-tenant."));
        EffectiveTenantSettings settings;
        try
        {
            settings = await PolicyServices.Of(_services).Settings.GetAsync(tenant, version: null, ct);
        }
        catch (AgentException exception) when (exception.Error.Code == AgentErrorCodes.TenantUnavailable)
        {
            throw new RunRefusedException(exception.Error, exception);
        }

        if (settings.Record is { Status: not TenantStatus.Active } record)
        {
            throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantSuspended,
                $"The tenant '{tenant}' is {record.Status.ToString().ToLowerInvariant()}; it starts no run."));
        }

        var prismOptions = _services.GetRequiredService<IOptions<PrismAgentsOptions>>();
        var ceiling = RunLimits.FromOptions(prismOptions.Value.Limits.Ceiling);
        if (settings.Settings.LimitCeiling is { } tenantCeiling)
        {
            ceiling = ceiling.NarrowTo(tenantCeiling);
        }

        var limits = (request?.Limits ?? RunLimits.FromOptions(prismOptions.Value.Limits)).NarrowTo(ceiling);
        if (_options.MaxSteps is { } steps)
        {
            limits = limits with { MaxSteps = Math.Min(steps, limits.MaxSteps) };
        }

        if (_options.TimeLimit is { } timeLimit)
        {
            limits = limits with { MaxActiveTime = timeLimit < limits.MaxActiveTime ? timeLimit : limits.MaxActiveTime };
        }

        var runs = _services.GetRequiredService<IRunStore>();
        var quota = new ConcurrentRunQuota(_services.GetRequiredService<ITenantStore>(), prismOptions, time, _services);
        await quota.CheckGatewayAsync(tenant, ct);
        var limit = await quota.LimitAsync(tenant, ct);
        var now = time.GetUtcNow();
        var id = RunId.New(time);
        var sessionId = SessionOf(session, time);
        var admission = await runs.CreateAsync(tenant, new NewRun
        {
            Id = id,
            Session = sessionId,
            SessionDefaults = new NewSession { User = request?.User?.Id, EntryAgent = _name, CreatedAt = now },
            User = request?.User?.Id,
            AgentName = _name,
            AgentVersion = "governed",
            ConfigHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"governed|{_name}|{InnerAgent.GetType().FullName}"))),
            IdempotencyKey = request?.IdempotencyKey,
            Limits = limits,
            Input = [.. input.Select((m, i) => NewMessage.From(m, now, id, step: null, ordinal: i))],
            ConcurrentRunLimit = limit,
            CreatedAt = now,
        }, ct);
        switch (admission.Outcome)
        {
            case RunAdmissionOutcome.QuotaExceeded:
                throw ConcurrentRunQuota.Refusal(tenant, admission.ActiveRuns, limit);
            case RunAdmissionOutcome.IdempotencyConflict or RunAdmissionOutcome.Existing:
                throw new RunRefusedException(AgentErrorCatalogue.Create(AgentErrorCodes.RunIdempotencyConflict,
                    "A governed agent's run cannot be repeated by its idempotency key: its loop is not journalled step by step. Use a new key."));
        }

        quota.Admitted(tenant, admission.ActiveRuns, limit);
        await runs.ProjectAsync(tenant, id, new RunProjection { Status = RunStatus.Running, Sequence = 1, At = now }, ct);
        return new GovernedRun(_services, _options, admission.Run!, settings.Settings.Tools, limits, ct);
    }

    // The session of the session store that the framework session carries; a new one for a run without a session.
    private static SessionId SessionOf(AgentSession? session, TimeProvider time)
    {
        if (session is null)
        {
            return SessionId.New(time);
        }

        if (session.StateBag.TryGetValue<string>(SessionKey, out var text, AIJsonUtilities.DefaultOptions) && SessionId.TryParse(text, out var known))
        {
            return known;
        }

        var created = SessionId.New(time);
        session.StateBag.SetValue(SessionKey, created.Value, AIJsonUtilities.DefaultOptions);
        return created;
    }
}

/// <summary>A run of a governed agent in progress: its record, its limits, its time limit and cancellation, and the calls its tools received.</summary>
internal sealed class GovernedRun : IDisposable
{
    private readonly IServiceProvider _services;
    private readonly GovernedAgentOptions _options;
    private readonly ToolPolicy? _policy;
    private readonly RunLimits _limits;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _cancellation;
    private readonly CancellationToken _caller;
    private readonly DateTimeOffset _startedAt;
    private readonly List<GovernedCall> _calls = [];
    private bool _stepLimitReached;

    public GovernedRun(IServiceProvider services, GovernedAgentOptions options, RunRecord record, ToolPolicy? policy, RunLimits limits, CancellationToken caller)
    {
        _services = services;
        _options = options;
        _policy = policy;
        _limits = limits;
        _time = services.GetRequiredService<TimeProvider>();
        _caller = caller;
        _startedAt = _time.GetUtcNow();
        Record = record;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller);
        _cancellation.CancelAfter(limits.MaxActiveTime);
    }

    public RunRecord Record { get; }

    public CancellationToken Token => _cancellation.Token;

    // The tool controls of design 04, section 3.2, for one call: the step limit in rounds of calls; a risk class for the tool (TOOL-6); the
    // tenant's tool policy; the call's timeout. A denied call is answered to the model with the reason, and the loop goes on.
    public async ValueTask<object?> InvokeAsync(FunctionInvocationContext context, Func<FunctionInvocationContext, CancellationToken, ValueTask<object?>> next,
        CancellationToken ct)
    {
        if (context.Iteration + 1 >= _limits.MaxSteps)
        {
            // The last round the limit allows: its calls run, and the loop asks the model no more.
            context.Terminate = true;
            _stepLimitReached = true;
        }

        var name = context.Function.Name;
        var call = new GovernedCall(context.CallContent.CallId, name, _time.GetUtcNow());
        lock (_calls)
        {
            _calls.Add(call);
        }

        if (!_options.ToolRisks.TryGetValue(name, out var risk))
        {
            return call.Deny(ToolRisk.Destructive, $"The tool '{name}' has no risk class; a governed agent's tools each declare one (GovernedAgentOptions.ToolRisks).");
        }

        if (_policy is not null && !_policy.Permits(new ToolDescriptor { Name = name, Description = name, ParameterSchema = context.Function.JsonSchema, Risk = risk }))
        {
            return call.Deny(risk, $"The tenant does not permit the tool '{name}' ({risk}).");
        }

        call.Risk = risk;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.ToolTimeout);
        try
        {
            var result = await next(context, timeout.Token);
            call.Settle(true, result, null, _time.GetUtcNow());
            return result;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            call.Settle(false, null, "tool.timeout", _time.GetUtcNow());
            return $"The tool '{name}' did not answer within {_options.ToolTimeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds.";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            call.Settle(false, null, AgentErrorCodes.ToolFailed, _time.GetUtcNow());
            throw;
        }
    }

    // The run's one step, journalled once the loop has ended: T1 with the response and its calls, T3 and T4 for each call that ran, T5 with the
    // messages, the usage and the end. A step limit reached ends the run failed, as for an agent of the catalogue.
    public async ValueTask CompleteAsync(AgentResponse response)
    {
        var journal = _services.GetRequiredService<IStepJournal>();
        var tenant = Record.Tenant;
        var now = _time.GetUtcNow();
        var usage = StepUsageReader.Read(new ChatResponse { Usage = response.Usage }).Usage;
        var requested = response.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToList();
        var records = new List<ToolCallRecord>();
        foreach (var (content, ordinal) in requested.Select((c, i) => (c, i)))
        {
            var call = Find(content.CallId);
            records.Add(new ToolCallRecord
            {
                CallId = content.CallId,
                Ordinal = ordinal,
                Tool = content.Name,
                Risk = call?.Risk ?? ToolRisk.Destructive,
                Origin = ToolCallOrigin.Model,
                Arguments = JsonSerializer.SerializeToElement(content.Arguments ?? new Dictionary<string, object?>(),
                    AIJsonUtilities.DefaultOptions.GetTypeInfo<IDictionary<string, object?>>()),
                Verdict = call is { Denied: false } ? ToolVerdict.Allow : ToolVerdict.Deny,
                VerdictReason = call?.Reason ?? (call is null ? "The agent's loop did not invoke the call." : null),
            });
        }

        await journal.RecordResponseAsync(tenant, Record.Id, 0, new ModelResponseRecord
        {
            AgentName = Record.AgentName,
            Response = JsonSerializer.SerializeToElement(response.Messages, AIJsonUtilities.DefaultOptions.GetTypeInfo<IList<ChatMessage>>()),
            FinishReason = response.FinishReason?.Value,
            Usage = usage,
            StartedAt = _startedAt,
            RespondedAt = now,
        }, records, CancellationToken.None);
        foreach (var record in records.Where(r => r.Verdict == ToolVerdict.Allow))
        {
            var call = Find(record.CallId)!;
            await journal.MarkCallStartedAsync(tenant, Record.Id, 0, record.CallId, call.StartedAt, CancellationToken.None);
            await journal.RecordResultAsync(tenant, Record.Id, 0, record.CallId, new ToolResultRecord
            {
                Succeeded = call.Succeeded,
                Result = call.Result is { } result ? JsonSerializer.SerializeToElement(result, AIJsonUtilities.DefaultOptions.GetTypeInfo<object>()) : null,
                ErrorCode = call.ErrorCode,
                CompletedAt = call.CompletedAt ?? now,
            }, Audit(record, call.ErrorCode, call.CompletedAt ?? now), CancellationToken.None);
        }

        var end = _stepLimitReached
            ? new RunEnd
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.StepLimit,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunStepLimit, $"The run reached its limit of {_limits.MaxSteps} steps."),
            }
            : new RunEnd { Status = RunStatus.Completed, Reason = RunEndReason.Completed, Output = response.Text };
        await journal.CommitStepAsync(tenant, Record.Id, 0, new StepCommit
        {
            Writer = "governed",
            Messages = [.. response.Messages.Select((m, i) => NewMessage.From(m, now, Record.Id, step: 0, ordinal: i))],
            Usage = usage,
            ActiveTime = now - _startedAt,
            End = end,
            CommittedAt = now,
        }, CancellationToken.None);
        if (end.Error is { } error)
        {
            throw new AgentRunFailedException(Record.Id, error);
        }
    }

    // The end of a run whose loop threw: the caller's cancellation, the time limit, a failure of model access, or another failure.
    public async ValueTask<Exception> FailAsync(Exception exception, CancellationToken ct)
    {
        var completion = exception switch
        {
            OperationCanceledException when _caller.IsCancellationRequested => new RunCompletion
            {
                Status = RunStatus.Cancelled,
                Reason = RunEndReason.Cancelled,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, "The run was cancelled."),
            },
            OperationCanceledException => new RunCompletion
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.TimeLimit,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunTimeLimit, $"The run reached its time limit of {_limits.MaxActiveTime}."),
            },
            _ when ModelErrorMapper.Map(exception) is { EndReason: { } reason } failure => new RunCompletion { Status = RunStatus.Failed, Reason = reason, Error = failure.Error },
            _ => new RunCompletion
            {
                Status = RunStatus.Failed,
                Reason = RunEndReason.ModelFailed,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.Unexpected, $"The governed agent failed: {Prism.Gateway.Hosting.SecretMasker.Mask(exception.Message)}"),
            },
        };
        await new RunEnder(_services.GetRequiredService<IRunStore>(), _services.GetRequiredService<IStepJournal>(), _time)
            .EndAsync(Record.Tenant, Record.Id, completion, null, CancellationToken.None);
        return completion.Status == RunStatus.Cancelled && ct.IsCancellationRequested
            ? new OperationCanceledException("The run was cancelled.", exception, ct)
            : new AgentRunFailedException(Record.Id, completion.Error!, exception);
    }

    public void Dispose() => _cancellation.Dispose();

    private GovernedCall? Find(string callId)
    {
        lock (_calls)
        {
            return _calls.LastOrDefault(c => string.Equals(c.CallId, callId, StringComparison.Ordinal));
        }
    }

    private AuditRecordDraft Audit(ToolCallRecord call, string? errorCode, DateTimeOffset at) => new()
    {
        ActorKind = "agent",
        ActorId = Record.AgentName,
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = call.Tool,
        Outcome = errorCode is null ? "succeeded" : "failed",
        Run = Record.Id,
        Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["step"] = "0", ["call_id"] = call.CallId, ["risk"] = call.Risk.ToString() },
        At = at,
    };
}

/// <summary>A call that a governed agent's loop invoked, and what came of it.</summary>
internal sealed class GovernedCall(string callId, string tool, DateTimeOffset startedAt)
{
    public string CallId { get; } = callId;

    public string Tool { get; } = tool;

    public DateTimeOffset StartedAt { get; } = startedAt;

    public ToolRisk Risk { get; set; } = ToolRisk.Destructive;

    public bool Denied { get; private set; }

    public string? Reason { get; private set; }

    public bool Succeeded { get; private set; }

    public object? Result { get; private set; }

    public string? ErrorCode { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public string Deny(ToolRisk risk, string reason)
    {
        Risk = risk;
        Denied = true;
        Reason = reason;
        return reason;
    }

    public void Settle(bool succeeded, object? result, string? errorCode, DateTimeOffset at)
    {
        Succeeded = succeeded;
        Result = result;
        ErrorCode = errorCode;
        CompletedAt = at;
    }
}

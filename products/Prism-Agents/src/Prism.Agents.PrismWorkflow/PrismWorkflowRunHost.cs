using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Dispatch;
using ApprovalDecision = Prism.Agents.Hosting.ApprovalDecision;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The run host on Prism AI Workflow (design 08, section 3; STA-1, STA-2, STA-3, STA-11): each run is an instance of the run graph of its
/// agent's version, started with the run as its idempotency key, advanced one journalled step per superstep, parked without a lease while it
/// waits, and resumed from its checkpoint on any instance. Prism AI Workflow's record is the authority for the run's status; its event store
/// holds the run's events. Every member reads the instance first and refuses, as a run that does not exist, one of another tenant (design 08,
/// section 3.10).</summary>
internal sealed class PrismWorkflowRunHost : IRunHost
{
    public const string HostId = "prism-workflow";

    /// <summary>Who Prism AI Workflow's records name for what this host does on a run's behalf.</summary>
    public const string Actor = "prism-agents";

    private readonly IServiceProvider _services;
    private readonly IRunStore _runs;
    private readonly IRunEndWriter _ends;
    private readonly SuspendRequests _suspensions;
    private readonly PrismWorkflowRunHostOptions _options;
    private readonly RunHostRole _role;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public PrismWorkflowRunHost(IServiceProvider services, IRunStore runs, IRunEndWriter ends, SuspendRequests suspensions, IOptions<PrismWorkflowRunHostOptions> options,
        PrismWorkflowHostRole role, TimeProvider time, ILoggerFactory? loggers = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(role);
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _runs = runs ?? throw new ArgumentNullException(nameof(runs));
        _ends = ends ?? throw new ArgumentNullException(nameof(ends));
        _suspensions = suspensions ?? throw new ArgumentNullException(nameof(suspensions));
        _options = options.Value;
        _role = role.Role;
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = loggers?.CreateLogger<PrismWorkflowRunHost>() ?? (ILogger)NullLogger.Instance;
        Instance = RunGraphServices.HostInstanceOf(_options);
    }

    /// <remarks>Durable. Prism AI Workflow enforces an approval's assignees, quorum, expiry and separation of duties
    /// (<see cref="RunHostCapabilities.ApproverRules"/>), keeps its approvals in a queue (<see cref="RunHostCapabilities.ApprovalQueue"/>, WP-4.7),
    /// and keeps a tenant's policy for each tool in its gate configuration (<see cref="RunHostCapabilities.TenantApprovalPolicy"/>, WP-4.9).</remarks>
    public RunHostDescriptor Descriptor { get; } = new(HostId, Durable: true, RunHostCapabilities.ApprovalQueue | RunHostCapabilities.ApproverRules
        | RunHostCapabilities.TenantApprovalPolicy | RunHostCapabilities.OperatorSuspend | RunHostCapabilities.Erase);

    /// <summary>This process, as the leases and the segments' commits name it.</summary>
    public string Instance { get; }

    private IInstanceStore Instances => _services.GetRequiredService<IInstanceStore>();

    private IInstanceControl Control => _services.GetRequiredService<IInstanceControl>();

    public async ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var record = await _runs.GetAsync(request.Tenant, request.Run, ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{request.Tenant}' has no run '{request.Run}' to start."));
        var tenant = request.Tenant.Value;
        var key = request.Run.ToString();
        using var scope = TenantScope.Begin(tenant);
        if (await Instances.FindByIdempotencyKeyAsync(tenant, key, ct) is { } existing)
        {
            return new RunHostStart(true, existing.InstanceId);
        }

        // The record is the authority for the agent and its version: admission wrote them (design 08, section 3.2).
        var context = JsonSerializer.SerializeToElement(new AgentRunContext(RunCursor.Start(request.Tenant, request.Run)), JsonOptions.Default);
        StartResult result;
        try
        {
            result = await _services.GetRequiredService<IInstanceLauncher>().StartAsync(AgentRunWorkflow.NameOf(record.AgentName), record.AgentVersion, new StartInstanceRequest
            {
                Context = context,
                CorrelationId = key,
                MaxAttempts = _options.MaxAttempts,
                InitiatorId = record.User?.ToString() ?? request.InitiatedBy,
                ClaimImmediately = request.Mode == RunStartMode.Interactive && _role.HasFlag(RunHostRole.Worker),
            }, tenant, key, ct);
        }
        catch (Exception e) when (e is not (OperationCanceledException or AgentException))
        {
            // Two starts with one key at once: the store refused the second instance, which the launcher does not catch (design 08, section 3.2).
            if (await Instances.FindByIdempotencyKeyAsync(tenant, key, CancellationToken.None) is not { } raced)
            {
                throw;
            }

            _logger.LogDebug(e, "A concurrent start of the run {Run} created its instance first.", request.Run);
            return new RunHostStart(true, raced.InstanceId);
        }

        switch (result.Kind)
        {
            case StartResultKind.Accepted or StartResultKind.Duplicate when result.Instance is { } instance:
                await _runs.SetHostReferenceAsync(request.Tenant, request.Run, instance.InstanceId, ct);
                return new RunHostStart(result.Kind == StartResultKind.Duplicate, instance.InstanceId);
            case StartResultKind.UnknownWorkflow:
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.AgentVersionUnavailable,
                    $"The version '{record.AgentVersion}' of the agent '{record.AgentName}' is not one the host can run."));
            default:
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.HostStartRefused,
                    $"Prism AI Workflow refused the start of the run '{request.Run}': {Describe(result.Errors)}"));
        }
    }

    public async ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var instance = await FindAsync(tenant, run, ct);
        using var scope = TenantScope.Begin(tenant.Value);
        if (answer.Approval is { } decision)
        {
            await DecideAsync(tenant, run, instance, answer, decision, ct);
            return;
        }

        // A superstep replayed after its process stopped before its checkpoint raises the question again, under a new request of Prism AI
        // Workflow, and the request raised before stays pending (found by WP-4.13): the newest pending one is the one the instance waits on, and
        // the older ones are closed with the same answer, so that none is left pending and none is answered in its place.
        var requests = _services.GetRequiredService<IExternalRequestStore>();
        var matching = (await requests.ListForInstanceAsync(instance.InstanceId, ct))
            .Where(r => r.PortId == AgentRunWorkflow.InputId && QuestionOf(r) is { } asked && asked.InputRequestId == answer.RequestId)
            .OrderByDescending(r => r.CreatedAt).ToList();
        var question = matching.FirstOrDefault(r => r.State == ExternalRequestState.Pending) ?? matching.FirstOrDefault();
        if (question is null)
        {
            throw NotWaiting(run, answer.RequestId);
        }

        if (question.State != ExternalRequestState.Pending)
        {
            return;
        }

        var signal = QuestionOf(question)! with { Kind = TurnSignalKind.Answered, Answer = answer.Input, AnsweredBy = answer.AnsweredBy, AnsweredAt = answer.AnsweredAt };
        // Bound to the port's answer type by Prism AI Workflow, with its own serializer options.
        var response = JsonSerializer.SerializeToElement(signal, JsonOptions.Default);
        var responded = await Control.RespondAsync(instance.InstanceId, question.RequestId, response, Principal(answer.AnsweredBy, null), tenant.Value, ct);
        if (responded.Kind == ControlResultKind.NotFound)
        {
            throw NotFound(tenant, run);
        }

        foreach (var stale in matching.Where(r => r.State == ExternalRequestState.Pending && r.RequestId != question.RequestId))
        {
            await requests.TryAnswerAsync(instance.InstanceId, stale.RequestId, response.GetRawText(), answer.AnsweredBy, answer.AnsweredAt, ct);
        }

        await WakeAsync(instance.InstanceId, ct);
    }

    public async ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        var instance = await FindAsync(tenant, run, ct);
        if (instance.Status.IsTerminal())
        {
            throw AlreadyEnded(run, instance.Status);
        }

        _suspensions.Cancel(instance.InstanceId);
        var result = await Control.CancelAsync(instance.InstanceId, reason ?? "Cancelled.", null, tenant.Value, ct);
        switch (result.Kind)
        {
            case ControlResultKind.NotFound:
                throw NotFound(tenant, run);
            case ControlResultKind.AlreadyTerminal:
                throw AlreadyEnded(run, result.Instance?.Status ?? instance.Status);
        }

        // The run's record ends with the instance; its last event is the instance's own, instance.cancelled (design 08, section 3.6).
        await _ends.EndAsync(tenant, run, RunStatusMapper.Cancelled(reason), null, ct);
    }

    public async ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        var instance = await FindAsync(tenant, run, ct);
        if (instance.Status.IsTerminal())
        {
            throw AlreadyEnded(run, instance.Status);
        }

        // A run in a step on this process finishes the step, and its turn suspends its instance before it starts another (design 08, section
        // 3.5). Any other is suspended at once: a parked or claimable instance holds nothing, and one held by another process stops there and
        // resumes from its last checkpoint, which its journal makes a replay.
        if (instance.Status == InstanceStatus.Running && string.Equals(instance.LeaseOwner, Instance, StringComparison.Ordinal))
        {
            _suspensions.Request(instance.InstanceId, reason);
            return;
        }

        var result = await Control.SuspendAsync(instance.InstanceId, reason ?? "Suspended.", null, tenant.Value, ct);
        switch (result.Kind)
        {
            case ControlResultKind.NotFound:
                throw NotFound(tenant, run);
            case ControlResultKind.AlreadyTerminal:
                throw AlreadyEnded(run, result.Instance?.Status ?? instance.Status);
        }
    }

    public async ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        var instance = await FindAsync(tenant, run, ct);
        if (_suspensions.Cancel(instance.InstanceId))
        {
            // Asked for and not yet taken: the run goes on as if it had not been asked.
            return;
        }

        if (instance.Status != InstanceStatus.Suspended)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotSuspended, $"The run '{run}' is not suspended."));
        }

        var result = await Control.ResumeSuspendedAsync(instance.InstanceId, reason ?? "Resumed.", null, tenant.Value, ct);
        switch (result.Kind)
        {
            case ControlResultKind.NotFound:
                throw NotFound(tenant, run);
            case ControlResultKind.InvalidState or ControlResultKind.AlreadyTerminal:
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotSuspended, $"The run '{run}' is not suspended."));
        }

        await WakeAsync(instance.InstanceId, ct);
    }

    public async ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        if (await FindOrNullAsync(tenant, run, ct) is not { } instance)
        {
            return null;
        }

        using var scope = TenantScope.Begin(tenant.Value);
        var status = RunStatusMapper.Status(instance.Status, out var unknown);
        if (unknown)
        {
            _logger.LogWarning("The instance {Instance} of the run {Run} has the status {Status}, which the host does not know; it is reported as running.",
                instance.InstanceId, run, instance.Status);
        }

        var record = await _runs.GetAsync(tenant, run, ct);
        var sequence = 0L;
        if (record is not null)
        {
            var mapper = new PrismWorkflowEventMapper(record);
            await foreach (var e in _services.GetRequiredService<IEventStore>().ReadAsync(instance.InstanceId, 0, ct))
            {
                mapper.Map(e);
            }

            sequence = mapper.Sequence;
        }

        var pending = status is RunStatus.WaitingForApproval or RunStatus.WaitingForInput or RunStatus.Suspended
            ? await PendingAsync(instance, ct)
            : [];
        return new RunHostState(run, status, instance.UpdatedAt, instance.InstanceId, sequence, pending);
    }

    public async IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        if (await FindOrNullAsync(tenant, run, ct) is not { } instance || await _runs.GetAsync(tenant, run, ct) is not { } record)
        {
            yield break;
        }

        await foreach (var e in new RunEventReader(_services, instance.InstanceId, tenant.Value, record).ReadAsync(afterSequence, follow, ct))
        {
            yield return e;
        }
    }

    public async ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        if (await FindOrNullAsync(tenant, run, ct) is not { } instance)
        {
            return;
        }

        _suspensions.Cancel(instance.InstanceId);
        var eraser = _services.GetRequiredService<IInstanceEraser>();
        var result = await eraser.EraseInstanceAsync(instance.InstanceId, tenant.Value, Actor, ct);
        if (result.Kind == ErasureResultKind.Running)
        {
            // A run in a step is stopped first, then erased once its process has let it go.
            await Control.CancelAsync(instance.InstanceId, "Erased on request.", null, tenant.Value, ct);
            for (var attempt = 0; attempt < 100 && result.Kind == ErasureResultKind.Running; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
                result = await eraser.EraseInstanceAsync(instance.InstanceId, tenant.Value, Actor, ct);
            }
        }

        if (result.Kind is not (ErasureResultKind.Erased or ErasureResultKind.NotFound))
        {
            throw EraseFailed($"Prism AI Workflow did not erase the run '{run}': {result.Kind}. {result.Detail}", result.Kind);
        }
    }

    public async ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct)
    {
        var result = await _services.GetRequiredService<IInstanceEraser>().EraseTenantAsync(tenant.Value, Actor, ct);
        if (result.Kind is not (ErasureResultKind.Erased or ErasureResultKind.NotFound))
        {
            throw EraseFailed($"Prism AI Workflow did not erase the tenant '{tenant}': {result.Kind}. {result.Detail}", result.Kind);
        }
    }

    // host.erase_failed: an instance still running may be erased by a later attempt; a store that cannot erase will not (WP-4.12).
    private static AgentException EraseFailed(string message, ErasureResultKind kind) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.HostEraseFailed, message) with { Retryable = kind == ErasureResultKind.Running });

    /// <summary>The instance of a run, or null for a run the tenant does not have, or that the host does not hold.</summary>
    internal async ValueTask<WorkflowInstance?> FindOrNullAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        using var scope = TenantScope.Begin(tenant.Value);
        var instance = await Instances.FindByIdempotencyKeyAsync(tenant.Value, run.ToString(), ct);
        return instance is not null && string.Equals(instance.TenantId, tenant.Value, StringComparison.Ordinal) ? instance : null;
    }

    private async ValueTask<WorkflowInstance> FindAsync(TenantId tenant, RunId run, CancellationToken ct) =>
        await FindOrNullAsync(tenant, run, ct) ?? throw NotFound(tenant, run);

    // A decision goes to Prism AI Workflow's approval service with the decider's identity, which checks the tenant, the assignees, the quorum and
    // the separation of duties, stores it, and wakes the run once its last approval is settled (design 08, sections 4.2 and 4.3).
    private async ValueTask DecideAsync(TenantId tenant, RunId run, WorkflowInstance instance, RequestAnswer answer, Hosting.ApprovalOutcome decision, CancellationToken ct)
    {
        var approvals = _services.GetRequiredService<IApprovalStore>();
        var approval = await approvals.FindByIdempotencyKeyAsync(instance.InstanceId, answer.RequestId, ct);
        if (approval is null)
        {
            throw NotWaiting(run, answer.RequestId);
        }

        if (approval.State != ApprovalState.Pending)
        {
            // A second answer to a settled request changes nothing (design 08, section 1).
            return;
        }

        // An edit goes to the journal with the call, and Prism AI Workflow keeps its hash and nothing else (design 08, section 4.2; WP-4.7).
        JsonElement? modified = null;
        if (decision is { Decision: ApprovalDecision.Approved, EditedArguments: { } edited })
        {
            if (!approval.AllowModification)
            {
                // Refused before Prism AI Workflow sees it, and audited as a refusal of its own would be (WP-4.8).
                if (_services.GetService<Audit.IAuditWriter>() is { } audit)
                {
                    await audit.WriteAsync(tenant, new AuditRecordDraft
                    {
                        ActorKind = Audit.AuditActorKinds.User,
                        ActorId = decision.DecidedBy,
                        Action = Audit.AuditActions.ApprovalDecisionRefused,
                        TargetKind = "approval",
                        TargetId = answer.RequestId,
                        Outcome = Audit.AuditOutcomes.Denied,
                        Run = run,
                        Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = "edit not allowed" },
                        At = _time.GetUtcNow(),
                    }, ct);
                }

                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused,
                    $"The decision on the request '{answer.RequestId}' is refused: this request does not allow an approver to edit the arguments."));
            }

            modified = EditReference.Write(await ProposeAsync(tenant, run, answer.RequestId, edited, ct));
        }

        var decider = AgentTurnExecutor.Principal(decision.DecidedBy)!;
        var input = new ApprovalDecisionInput
        {
            Decision = decision.Decision switch
            {
                ApprovalDecision.Approved when modified is not null => ApprovalOutcomeKind.ApproveWithModification,
                ApprovalDecision.Approved => ApprovalOutcomeKind.Approve,
                _ => ApprovalOutcomeKind.Reject,
            },
            Comment = decision.Reason,
            DeciderIdOverride = decider,
            ModifiedInput = modified,
        };
        // The caller was admitted by Prism-Agents' own authorisation before the host was called (IRunControl, approvals.decide): for an approval
        // that names no assignee, which only a request without terms raises, the host vouches for it with Prism AI Workflow's approver permission.
        var permission = approval.Assignees.Count == 0 ? _services.GetService<IOptions<WorkflowHostOptions>>()?.Value.Approvals.ApproverPermission : null;
        var result = await _services.GetRequiredService<IApprovalService>().ApplyDecisionAsync(approval.ApprovalId, input,
            Principal(decider, answer.DeciderGroups, permission), tenant.Value, ct);
        switch (result.Kind)
        {
            case DecisionResultKind.Accepted:
                await WakeAsync(instance.InstanceId, ct);
                return;
            case DecisionResultKind.QuorumPending or DecisionResultKind.AlreadyDecided:
                return;
            case DecisionResultKind.NotFound:
                throw NotFound(tenant, run);
            case DecisionResultKind.Forbidden:
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused,
                    $"'{decision.DecidedBy}' may not decide the request '{answer.RequestId}': {result.Detail}"));
            default:
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused,
                    $"The decision on the request '{answer.RequestId}' was refused ({result.Kind}): {result.Detail}"));
        }
    }

    // The edit of an approval, kept with the call in the journal under its hash, unless the journal keeps it already (IRunControl proposed it).
    private async ValueTask<string> ProposeAsync(TenantId tenant, RunId run, string requestId, JsonElement edited, CancellationToken ct)
    {
        var sha256 = ApprovalArguments.Sha256(edited);
        if (EditReference.Call(run, requestId) is not { } named)
        {
            return sha256;
        }

        var journal = _services.GetRequiredService<IStepJournal>();
        var call = (await journal.ReadAsync(tenant, run, named.Step, ct)).Step?.Calls.FirstOrDefault(c => string.Equals(c.CallId, named.CallId, StringComparison.Ordinal));
        if (call is not { ProposedArgumentsSha256: { } stored } || !string.Equals(stored, sha256, StringComparison.Ordinal))
        {
            await journal.RecordProposedArgumentsAsync(tenant, run, named.Step, named.CallId, edited, sha256, ct);
        }

        return sha256;
    }

    // A run woken from a park or a suspension is claimed at once by this process where it executes runs, rather than at the dispatcher's next
    // poll; another process's dispatcher may take it as well, and one claim wins.
    private async ValueTask WakeAsync(string instanceId, CancellationToken ct)
    {
        if (!_role.HasFlag(RunHostRole.Worker) || _services.GetService<DispatcherService>() is not { } dispatcher)
        {
            return;
        }

        try
        {
            await dispatcher.TryClaimAsync(instanceId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogDebug(e, "The instance {Instance} was not claimed at once; the dispatcher will take it.", instanceId);
        }
    }

    private async ValueTask<IReadOnlyList<PendingRequest>> PendingAsync(WorkflowInstance instance, CancellationToken ct)
    {
        var pending = new List<(int Ordinal, PendingRequest Request)>();
        foreach (var approval in await _services.GetRequiredService<IApprovalStore>().ListForInstanceAsync(instance.InstanceId, ct))
        {
            if (approval is not { State: ApprovalState.Pending, RaisedByNode: true } || ViewOf(approval) is not { } view)
            {
                continue;
            }

            pending.Add((view.Ordinal, new PendingRequest(view.RequestId, PendingRequestKind.Approval)
            {
                Step = view.Step,
                CallId = view.CallId,
                Tool = view.Tool,
                Approval = new ApprovalTerms
                {
                    Subject = approval.ExecutorId,
                    Rule = view.Rule ?? approval.ExecutorId,
                    Approvers = new ApproverRules
                    {
                        Assignees = [.. approval.Assignees],
                        RequiredApprovers = approval.RequiredApprovers,
                        EscalationAssignees = [.. approval.EscalationAssignees],
                        AllowEdit = approval.AllowModification,
                        SeparateFromRequester = approval.RequireSegregationOfDuties,
                    },
                    ExpiresAt = approval.ExpiresAt,
                    Reason = approval.Reason ?? view.Reason,
                },
            }));
        }

        var questions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in await _services.GetRequiredService<IExternalRequestStore>().ListForInstanceAsync(instance.InstanceId, ct))
        {
            // A question raised again by a replayed superstep is one question (see AnswerAsync).
            if (request is { PortId: AgentRunWorkflow.InputId, State: ExternalRequestState.Pending } && QuestionOf(request) is { InputRequestId: { } id } signal && questions.Add(id))
            {
                pending.Add((int.MaxValue, new PendingRequest(id, PendingRequestKind.Input) { Step = signal.Cursor.Step, Question = signal.Question, ExpiresAt = signal.ExpiresAt }));
            }
        }

        return [.. pending.OrderBy(p => p.Request.Step).ThenBy(p => p.Ordinal).Select(p => p.Request)];
    }

    internal static ApprovalRequestView? ViewOf(ApprovalRequest approval)
    {
        if (approval.ProposedInputJson is not { } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ApprovalRequestView>(json, RunEventJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static TurnSignal? QuestionOf(ExternalRequestRecord request)
    {
        if (request.RequestJson is not { } json)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<TurnSignal>(json, RunEventJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The decider as Prism AI Workflow checks it: the name, and the groups the caller vouches for as roles, against which a group:<name> assignee
    // is matched.
    private static ClaimsPrincipal Principal(string decider, IReadOnlyList<string>? groups, string? permission = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, decider), new(ClaimTypes.Name, decider) };
        claims.AddRange((groups ?? []).Select(g => new Claim(ClaimTypes.Role, g)));
        if (permission is { Length: > 0 })
        {
            claims.Add(new Claim("permission", permission));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: HostId));
    }

    private static string Describe(IReadOnlyDictionary<string, string[]>? errors) =>
        errors is null || errors.Count == 0 ? "no reason was given." : string.Join("; ", errors.Select(e => $"{e.Key}: {string.Join(", ", e.Value)}"));

    private static AgentException NotFound(TenantId tenant, RunId run) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{tenant}' has no run '{run}' on this host."));

    private static AgentException NotWaiting(RunId run, string request) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotWaiting, $"The run '{run}' does not wait for the request '{request}'."));

    private static AgentException AlreadyEnded(RunId run, InstanceStatus status) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyEnded, $"The run '{run}' has ended ({status})."));
}

/// <summary>The roles of this process (design 08, section 3.1).</summary>
/// <param name="Role">The roles.</param>
internal sealed record PrismWorkflowHostRole(RunHostRole Role);

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Storage;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>The approvals of one park of a run on the in-process host (design 08, section 4.7; HIL-11): the same policy, request, approver
/// rules, expiry and decision semantics as on the durable host, with the pending requests held in this process's memory and each decision
/// journalled by the step it resumes. A decision counts only when the approver rules admit it (<see cref="ApproverCheck"/>): an assignee, by
/// name or group, not the user the run acts for where duties are separated, and an edit only where one is allowed; a refusal is
/// <c>approval.decision_refused</c>, audited. The quorum counts one approval per decider, and one rejection rejects. When a request expires on
/// the host's clock it escalates once where its rules name escalation approvers, and otherwise takes its action on expiry: a rejection, the end
/// of the run (applied by the stepper), or an approval where the deployment allows it. A pending request is lost with the process, as the
/// host's descriptor says (<c>Durable</c> is false). A question to the user with a time limit (<c>Prism:Agents:Approvals:QuestionExpiry</c>) is
/// answered on the host's clock with "no answer was given in time" when nobody answered it (design 08, section 4.6).</summary>
internal sealed class InProcessApprovals : IDisposable
{
    /// <summary>Who an expiry is recorded as decided by.</summary>
    public const string ExpiryDecider = "system:expiry";

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _parked = new();
    private readonly Dictionary<string, Request> _requests = new(StringComparer.Ordinal);
    private readonly List<(PendingRequest Question, DateTimeOffset ExpiresAt)> _questions = [];
    private readonly List<ITimer> _questionTimers = [];
    private readonly InProcessRun _entry;
    private readonly TimeProvider _time;
    private readonly ApprovalsOptions _options;
    private readonly IAuditWriter? _audit;
    private readonly ILogger _logger;
    private bool _disposed;

    public InProcessApprovals(InProcessRun entry, IReadOnlyList<PendingRequest> requests, TimeProvider time, ApprovalsOptions options, IServiceProvider? services, ILogger logger)
    {
        _entry = entry;
        _time = time;
        _options = options;
        _audit = services?.GetService<IAuditWriter>();
        _logger = logger;
        foreach (var request in requests.Where(r => r.Kind == PendingRequestKind.Approval && r.Approval is not null))
        {
            _requests[request.RequestId] = new Request(request, request.Approval!);
        }

        foreach (var question in requests.Where(r => r.Kind == PendingRequestKind.Input))
        {
            if (question.ExpiresAt is { } expiresAt)
            {
                _questions.Add((question, expiresAt));
            }
        }
    }

    /// <summary>The answer a question to the user receives when its time limit passes: the model reads it as the call's result.</summary>
    public static System.Text.Json.JsonElement NoAnswer { get; } = Tools.Results.ToolResultPolicy.Str("No answer was given in time.");

    /// <summary>Cancelled when the park ends: what works for the park, such as an inline approver, stops then.</summary>
    public CancellationToken Parked => _parked.Token;

    /// <summary>The requests whose approver rules this host enforces.</summary>
    public IReadOnlyCollection<string> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests.Keys];
            }
        }
    }

    /// <summary>Arms each request's expiry on the host's clock. A request already past its expiry, such as one raised again after a restart of
    /// its step, takes its action at once.</summary>
    /// <param name="settle">Applies an answer that settles a request, as a decision through the host would.</param>
    public void Arm(Action<RequestAnswer> settle)
    {
        lock (_gate)
        {
            foreach (var request in _requests.Values)
            {
                Schedule(request, settle);
            }

            foreach (var (question, expiresAt) in _questions)
            {
                var due = expiresAt - _time.GetUtcNow();
                _questionTimers.Add(_time.CreateTimer(_ => Unanswered(question, settle), null, due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan));
            }
        }
    }

    // A question's time is up (design 08, section 4.6): it is answered with "no answer was given in time", unless a person answered first, in
    // which case the run no longer waits for it and the answer is refused.
    private void Unanswered(PendingRequest question, Action<RequestAnswer> settle)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
        }

        try
        {
            settle(new RequestAnswer(question.RequestId, null, NoAnswer, ExpiryDecider, _time.GetUtcNow()));
        }
        catch (Exception exception) when (exception is AgentException or InvalidOperationException)
        {
            _logger.LogDebug(exception, "The time limit of the question {Request} found nothing waiting.", question.RequestId);
        }
    }

    /// <summary>Takes a decision on a request: the answer that settles it, or null when the decision counted towards a quorum that is not yet
    /// reached, or the request was settled before.</summary>
    /// <param name="answer">The decision.</param>
    /// <param name="requester">The user the run acts for.</param>
    /// <returns>The settling answer, or null.</returns>
    /// <exception cref="AgentException"><c>approval.decision_refused</c>.</exception>
    public RequestAnswer? Decide(RequestAnswer answer, string? requester)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var outcome = answer.Approval ?? throw new ArgumentException("A decision carries an approval outcome.", nameof(answer));
        lock (_gate)
        {
            if (!_requests.TryGetValue(answer.RequestId, out var request) || request.Settled)
            {
                return null;
            }

            // A decision that arrives when the request's time is up is refused, even before the timer has taken the action on expiry: an
            // approval never counts after the expiry (HIL-5; WP-9.4, finding R-6).
            if (_time.GetUtcNow() >= request.ExpiresAt)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused,
                    $"The decision on the request '{answer.RequestId}' is refused: the request has expired."));
            }

            // A decision that a person names Expired or Cancelled is a rejection: only the host's clock expires a request.
            var approving = outcome.Decision == ApprovalDecision.Approved;
            if (ApproverCheck.Refusal(request.Terms.Approvers, request.Escalated, outcome.DecidedBy, answer.DeciderGroups, requester, approving && outcome.EditedArguments is not null)
                is { } refusal)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ApprovalDecisionRefused, $"The decision on the request '{answer.RequestId}' is refused: {refusal}"));
            }

            if (!approving)
            {
                return Settle(request, answer with { Approval = outcome with { Decision = ApprovalDecision.Rejected, EditedArguments = null } });
            }

            // One approval per person, whichever way the decider's name is written (WP-9.4, finding R-7).
            request.Approvals[ApproverCheck.Person(outcome.DecidedBy)] = outcome;
            if (request.Approvals.Count < request.Terms.Approvers.RequiredApprovers)
            {
                return null;
            }

            // The quorum is reached: the deciders are named together, and the last edit of the arguments, if any, is what runs.
            var edit = request.Approvals.Values.LastOrDefault(o => o.EditedArguments is not null)?.EditedArguments;
            var deciders = string.Join(",", request.Approvals.Values.Select(o => o.DecidedBy));
            return Settle(request, answer with { Approval = new ApprovalOutcome(ApprovalDecision.Approved, deciders, outcome.Reason, edit), AnsweredBy = deciders });
        }
    }

    /// <summary>Writes the audit record of a request raised, decided or refused (design 09, section 8.1; SEC-7). A record that cannot be written
    /// stops what it belongs to. The actor of a request raised is the agent; of a decision, the person who decided, or the host when the request
    /// expired.</summary>
    public async ValueTask AuditAsync(string action, string requestId, string actor, string outcome, IReadOnlyDictionary<string, string>? details, CancellationToken ct)
    {
        if (_audit is null)
        {
            return;
        }

        await _audit.WriteAsync(_entry.Tenant, new AuditRecordDraft
        {
            ActorKind = action == AuditActions.ApprovalRequested ? AuditActorKinds.Agent
                : string.Equals(actor, ExpiryDecider, StringComparison.Ordinal) ? AuditActorKinds.System : AuditActorKinds.User,
            ActorId = actor,
            Action = action,
            TargetKind = "approval",
            TargetId = requestId,
            Outcome = outcome,
            Run = _entry.Run,
            Details = details ?? new Dictionary<string, string>(),
            At = _time.GetUtcNow(),
        }, ct);
    }

    private async Task EscalatedAsync(PendingRequest pending, IReadOnlyList<string> escalationAssignees, IReadOnlyList<string> escalatedTo, DateTimeOffset expiresAt)
    {
        var requestId = pending.RequestId;
        try
        {
            await AuditAsync(AuditActions.ApprovalEscalated, requestId, ExpiryDecider, AuditOutcomes.Succeeded,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["escalated_to"] = string.Join(",", escalationAssignees) }, CancellationToken.None);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogError(exception, "The audit record of the escalation of the approval request {Request} could not be written.", requestId);
        }

        // approval.escalated as a run event too: a reader of the run learns who may now decide, and until when.
        try
        {
            if (_entry.Record is { } record)
            {
                await _entry.EmitAsync(new ApprovalEscalatedEvent
                {
                    Run = _entry.Run,
                    RootRun = record.RootRun,
                    ParentRun = record.ParentRun,
                    Agent = record.ActiveAgent ?? record.AgentName,
                    Step = pending.Step,
                    At = _time.GetUtcNow(),
                    RequestId = requestId,
                    EscalatedTo = escalatedTo,
                    ExpiresAt = expiresAt,
                }, CancellationToken.None);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogWarning(exception, "The event of the escalation of the approval request {Request} could not be emitted.", requestId);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var request in _requests.Values)
            {
                request.Timer?.Dispose();
            }

            foreach (var timer in _questionTimers)
            {
                timer.Dispose();
            }
        }

        _parked.Cancel();
        _parked.Dispose();
    }

    private static RequestAnswer Settle(Request request, RequestAnswer answer)
    {
        request.Settled = true;
        request.Timer?.Dispose();
        return answer;
    }

    private void Schedule(Request request, Action<RequestAnswer> settle)
    {
        request.Timer?.Dispose();
        request.Timer = null;
        var due = request.ExpiresAt - _time.GetUtcNow();
        if (due <= TimeSpan.Zero)
        {
            // Past its expiry already: the action is taken on another thread, never under this lock.
            ThreadPool.QueueUserWorkItem(_ => Expire(request, settle));
            return;
        }

        request.Timer = _time.CreateTimer(_ => Expire(request, settle), null, due, Timeout.InfiniteTimeSpan);
    }

    // The request's time is up: it escalates once where its rules name escalation approvers, and then takes its action on expiry.
    private void Expire(Request request, Action<RequestAnswer> settle)
    {
        RequestAnswer answer;
        lock (_gate)
        {
            if (_disposed || request.Settled)
            {
                return;
            }

            var rules = request.Terms.Approvers;
            if (!request.Escalated && rules.EscalationAssignees.Count > 0)
            {
                request.Escalated = true;
                request.ExpiresAt += rules.ExpiresAfter ?? _options.DefaultExpiry;
                _logger.LogInformation("The approval request {Request} of the run {Run} escalated to {Assignees}.", request.Pending.RequestId, _entry.Run,
                    string.Join(", ", rules.EscalationAssignees));
                Schedule(request, settle);

                // approval.escalated (WP-4.8), audited and emitted: written off the timer's thread, never under this lock.
                var escalatedTo = rules.Assignees.Concat(rules.EscalationAssignees).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var pending = request.Pending;
                var expiresAt = request.ExpiresAt;
                var escalationAssignees = rules.EscalationAssignees;
                ThreadPool.QueueUserWorkItem(_ => _ = EscalatedAsync(pending, escalationAssignees, escalatedTo, expiresAt));
                return;
            }

            var now = _time.GetUtcNow();
            var outcome = rules.OnExpiry == ApprovalExpiryAction.Approve && _options.AllowApproveOnExpiry
                ? new ApprovalOutcome(ApprovalDecision.Approved, ExpiryDecider, "The approval expired, and its rule approves on expiry.", null)
                : new ApprovalOutcome(ApprovalDecision.Expired, ExpiryDecider, "The approval expired.", null);
            answer = Settle(request, new RequestAnswer(request.Pending.RequestId, outcome, null, ExpiryDecider, now));
        }

        try
        {
            settle(answer);
        }
        catch (Exception exception) when (exception is AgentException or InvalidOperationException)
        {
            // The run stopped waiting meanwhile (cancelled, erased, ended): nothing waits for the expiry.
            _logger.LogDebug(exception, "The expiry of the approval request {Request} found nothing waiting.", answer.RequestId);
        }
    }

    private sealed class Request(PendingRequest pending, ApprovalTerms terms)
    {
        public PendingRequest Pending { get; } = pending;

        public ApprovalTerms Terms { get; } = terms;

        public DateTimeOffset ExpiresAt { get; set; } = terms.ExpiresAt;

        public bool Escalated { get; set; }

        public bool Settled { get; set; }

        public Dictionary<string, ApprovalOutcome> Approvals { get; } = new(StringComparer.Ordinal);

        public ITimer? Timer { get; set; }
    }
}

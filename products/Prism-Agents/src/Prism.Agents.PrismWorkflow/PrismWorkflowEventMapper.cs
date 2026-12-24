using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Turns an instance's stored events back into the run's events (design 08, section 3.6), read in the instance's order from its first
/// event: what the turn emitted (<c>custom.&lt;type&gt;</c>, <c>llm.completed</c>, <c>llm.delta</c>) as it was emitted, and what Prism AI
/// Workflow itself stored as the event of the run that it stands for. The instance's own machinery (supersteps, executors, the output, a park, a
/// yield, a claim) is not the run's and maps to nothing. A run's stored events take the gap-free sequence of their order among the run's events
/// (design 08, section 1), which a read from the first event gives the same every time. The mapper keeps what a later event needs of an
/// earlier one: an approval's request, a question's request, and whether the run's end was seen, so that an end is mapped once.</summary>
internal sealed class PrismWorkflowEventMapper(RunRecord run)
{
    private readonly Dictionary<string, ApprovalRequestView> _approvals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string RequestId, int Step)> _questions = new(StringComparer.Ordinal);
    private RunRecord _run = run;
    private bool _started;

    /// <summary>The sequence of the last run event mapped.</summary>
    public long Sequence { get; private set; }

    /// <summary>The instance's sequence of the last stored event read.</summary>
    public long InstanceSequence { get; private set; }

    /// <summary>Whether the run's last event has been mapped.</summary>
    public bool Ended { get; private set; }

    private string Agent => _run.ActiveAgent ?? _run.AgentName;

    /// <summary>Maps the events that follow with the run's record as it is now (its active agent may have changed), keeping what was learnt
    /// of the events already mapped: a mapper kept between reads goes on from <see cref="InstanceSequence"/>.</summary>
    /// <param name="record">The run's record, read again.</param>
    public void Refresh(RunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Id != _run.Id)
        {
            throw new ArgumentException("The record is of another run.", nameof(record));
        }

        _run = record;
    }

    /// <summary>Maps a stored event of the instance, in order; null for one that is not an event of the run.</summary>
    public RunHostEvent? Map(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.IsStreamOnly || envelope.Sequence <= 0)
        {
            return MapTransient(envelope);
        }

        if (envelope.Sequence <= InstanceSequence)
        {
            return null;
        }

        InstanceSequence = envelope.Sequence;
        var mapped = MapStored(envelope);
        if (mapped is null || (mapped is RunEndedEvent && Ended))
        {
            return null;
        }

        Ended |= mapped is RunEndedEvent;
        Sequence++;
        return new RunHostEvent(_run.Id, Sequence, mapped.At, mapped with { Sequence = Sequence });
    }

    /// <summary>Maps a live event that Prism AI Workflow delivers and never stores: a text delta.</summary>
    public RunHostEvent? MapTransient(EventEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (envelope.EventType != WorkflowEventTypes.LlmDelta || Carried(envelope) is not { IsTransient: true } delta)
        {
            return null;
        }

        return new RunHostEvent(_run.Id, 0, delta.At, delta with { Sequence = 0 });
    }

    private RunEvent? MapStored(EventEnvelope e)
    {
        if (e.EventType.StartsWith(Prism.Workflows.Core.NodeNotifier.CustomPrefix, StringComparison.Ordinal))
        {
            return Carried(e) is { IsTransient: false } emitted ? emitted : null;
        }

        return e.EventType switch
        {
            WorkflowEventTypes.LlmCompleted => Carried(e) as ModelCompletedEvent,
            WorkflowEventTypes.WorkflowStarted when !_started => Started(e),
            WorkflowEventTypes.ApprovalRequested => ApprovalRequested(e),
            WorkflowEventTypes.ApprovalDecided => ApprovalDecided(e),
            WorkflowEventTypes.ApprovalExpired => ApprovalExpired(e),
            WorkflowEventTypes.ApprovalEscalated => ApprovalEscalated(e),
            WorkflowEventTypes.RequestPending => InputRequested(e),
            WorkflowEventTypes.RequestAnswered => InputReceived(e),
            WorkflowEventTypes.InstanceSuspended => new RunSuspendedEvent
            {
                Run = _run.Id,
                RootRun = _run.RootRun,
                ParentRun = _run.ParentRun,
                Agent = Agent,
                At = e.OccurredAt,
                DryRun = _run.DryRun,
                Status = RunStatus.Suspended,
                Reason = Text(e, "reason"),
            },
            WorkflowEventTypes.InstanceResumed => new RunResumedEvent
            {
                Run = _run.Id,
                RootRun = _run.RootRun,
                ParentRun = _run.ParentRun,
                Agent = Agent,
                At = e.OccurredAt,
                DryRun = _run.DryRun,
                Reason = Text(e, "reason"),
            },
            WorkflowEventTypes.InstanceCancelled => EndOf(e, RunStatusMapper.Cancelled(Text(e, "reason"))),
            WorkflowEventTypes.WorkflowTerminated => Terminated(e),
            _ => null,
        };
    }

    private RunStartedEvent Started(EventEnvelope e)
    {
        _started = true;
        return new RunStartedEvent
        {
            Run = _run.Id,
            RootRun = _run.RootRun,
            ParentRun = _run.ParentRun,
            Agent = Agent,
            At = e.OccurredAt,
            DryRun = _run.DryRun,
            AgentVersion = _run.AgentVersion,
            Session = _run.Session,
        };
    }

    private ApprovalRequestedEvent? ApprovalRequested(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Property(root, "proposedInput") is not { ValueKind: JsonValueKind.String } proposed || Property(root, "approvalId") is not { ValueKind: JsonValueKind.String } id)
        {
            return null;
        }

        ApprovalRequestView? view;
        try
        {
            view = JsonSerializer.Deserialize<ApprovalRequestView>(proposed.GetString()!, RunEventJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (view is null || !string.Equals(view.Run, _run.Id.ToString(), StringComparison.Ordinal))
        {
            return null;
        }

        _approvals[id.GetString()!] = view;
        var assignees = Property(root, "assignees") is { ValueKind: JsonValueKind.Array } list
            ? [.. list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!)]
            : Array.Empty<string>();
        return new ApprovalRequestedEvent
        {
            Run = _run.Id,
            RootRun = _run.RootRun,
            ParentRun = _run.ParentRun,
            Agent = Agent,
            Step = view.Step,
            At = e.OccurredAt,
            DryRun = _run.DryRun,
            RequestId = view.RequestId,
            CallId = view.CallId,
            Tool = view.Tool,
            Approvers = assignees,
            ExpiresAt = Property(root, "expiresAt") is { ValueKind: JsonValueKind.String } expires && expires.TryGetDateTimeOffset(out var at) ? at : view.ExpiresAt,
        };
    }

    private ApprovalDecidedEvent? ApprovalDecided(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Text(root, "approvalId") is not { } id || !_approvals.TryGetValue(id, out var view)
            || !Enum.TryParse<ApprovalState>(Text(root, "state"), ignoreCase: true, out var state) || state == ApprovalState.Pending)
        {
            return null;
        }

        return Decided(e, view, state, Text(root, "deciderId"));
    }

    private ApprovalDecidedEvent? ApprovalExpired(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Text(root, "approvalId") is not { } id || !_approvals.TryGetValue(id, out var view)
            || !Enum.TryParse<ExpiryAction>(Text(root, "onExpiry"), ignoreCase: true, out var action) || action == ExpiryAction.Escalate)
        {
            return null;
        }

        return Decided(e, view, action switch
        {
            ExpiryAction.AutoApprove => ApprovalState.Approved,
            // An expiry that rejects is recorded as an expiry, as the in-process host records it (WP-4.8).
            _ => ApprovalState.Expired,
        }, null);
    }

    // The first expiry of an approval whose rule names escalation approvers (design 08, section 4.4): Prism AI Workflow adds them to the
    // assignees, extends the window once and stores approval.escalated, which the run's readers receive as the run event of that name.
    private ApprovalEscalatedEvent? ApprovalEscalated(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Text(root, "approvalId") is not { } id || !_approvals.TryGetValue(id, out var view))
        {
            return null;
        }

        return new ApprovalEscalatedEvent
        {
            Run = _run.Id,
            RootRun = _run.RootRun,
            ParentRun = _run.ParentRun,
            Agent = Agent,
            Step = view.Step,
            At = e.OccurredAt,
            DryRun = _run.DryRun,
            RequestId = view.RequestId,
            EscalatedTo = Property(root, "assignees") is { ValueKind: JsonValueKind.Array } list
                ? [.. list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.String).Select(a => a.GetString()!)]
                : [],
            ExpiresAt = Property(root, "expiresAt") is { ValueKind: JsonValueKind.String } expires && expires.TryGetDateTimeOffset(out var at) ? at : null,
        };
    }

    private ApprovalDecidedEvent Decided(EventEnvelope e, ApprovalRequestView view, ApprovalState state, string? decider) => new()
    {
        Run = _run.Id,
        RootRun = _run.RootRun,
        ParentRun = _run.ParentRun,
        Agent = Agent,
        Step = view.Step,
        At = e.OccurredAt,
        DryRun = _run.DryRun,
        RequestId = view.RequestId,
        Decision = state switch
        {
            ApprovalState.Approved => Hosting.ApprovalDecision.Approved,
            ApprovalState.Rejected => Hosting.ApprovalDecision.Rejected,
            ApprovalState.Expired => Hosting.ApprovalDecision.Expired,
            _ => Hosting.ApprovalDecision.Cancelled,
        },
        DecidedBy = string.IsNullOrWhiteSpace(decider) ? AgentTurnExecutor.ExpiryDecider : decider,
    };

    private InputRequestedEvent? InputRequested(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Text(root, "portId") != AgentRunWorkflow.InputId || Text(root, "requestId") is not { } portRequest || Property(root, "data") is not { ValueKind: JsonValueKind.Object } data)
        {
            return null;
        }

        TurnSignal? signal;
        try
        {
            signal = data.Deserialize<TurnSignal>(RunEventJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (signal?.InputRequestId is not { } request)
        {
            return null;
        }

        _questions[portRequest] = (request, signal.Cursor.Step);
        return new InputRequestedEvent
        {
            Run = _run.Id,
            RootRun = _run.RootRun,
            ParentRun = _run.ParentRun,
            Agent = Agent,
            Step = signal.Cursor.Step,
            At = e.OccurredAt,
            DryRun = _run.DryRun,
            RequestId = request,
            Question = signal.Question,
            ExpiresAt = signal.ExpiresAt,
        };
    }

    private InputReceivedEvent? InputReceived(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (Text(root, "requestId") is not { } portRequest || !_questions.TryGetValue(portRequest, out var question))
        {
            return null;
        }

        return new InputReceivedEvent
        {
            Run = _run.Id,
            RootRun = _run.RootRun,
            ParentRun = _run.ParentRun,
            Agent = Agent,
            Step = question.Step,
            At = e.OccurredAt,
            DryRun = _run.DryRun,
            RequestId = question.RequestId,
            AnsweredBy = Text(root, "actor") ?? "user",
        };
    }

    // An end that Prism AI Workflow decided, mapped when the run's own end was not emitted before it (design 08, sections 3.5 and 3.6).
    private RunEndedEvent? Terminated(EventEnvelope e)
    {
        using var payload = JsonDocument.Parse(e.PayloadJson);
        var root = payload.RootElement;
        if (!Enum.TryParse<InstanceStatus>(Text(root, "status"), ignoreCase: true, out var status))
        {
            return null;
        }

        return RunStatusMapper.End(status, Text(root, "reason")) is { } completion ? EndOf(e, completion) : null;
    }

    private RunEndedEvent EndOf(EventEnvelope e, RunCompletion completion) => new()
    {
        Run = _run.Id,
        RootRun = _run.RootRun,
        ParentRun = _run.ParentRun,
        Agent = Agent,
        At = e.OccurredAt,
        DryRun = _run.DryRun,
        Status = completion.Status,
        Reason = completion.Reason,
        Error = completion.Error,
        Usage = UsageTotals.None,
    };

    private static RunEvent? Carried(EventEnvelope e)
    {
        try
        {
            using var payload = JsonDocument.Parse(e.PayloadJson);
            var root = payload.RootElement;
            var json = e.EventType.StartsWith(Prism.Workflows.Core.NodeNotifier.CustomPrefix, StringComparison.Ordinal) ? root : Property(root, "runEvent");
            return json is { } element ? RunEventJson.Deserialize(element) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(EventEnvelope e, string name)
    {
        try
        {
            using var payload = JsonDocument.Parse(e.PayloadJson);
            return Text(payload.RootElement, name);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement root, string name) => Property(root, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static JsonElement? Property(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.Clone();
            }
        }

        return null;
    }
}

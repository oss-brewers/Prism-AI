using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Json;
using Prism.Studio.Planes;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using StudioApprovalDecision = Prism.Studio.Planes.ApprovalDecision;

namespace Prism.Studio.Planes.InProcess;

/// <summary>The services of Prism AI Workflow the run plane uses.</summary>
public sealed record WorkflowServices(
    IInstanceLauncher Launcher,
    IInstanceControl Control,
    IApprovalService Approvals,
    IApprovalStore ApprovalStore,
    IInstanceStore Instances,
    IEventStore Events,
    IInstanceEraser Eraser,
    IDomainEventPublisher Publisher)
{
    /// <summary>The store of the instances' requests, where the host has one: an answer is checked against its question's form (T7.4).</summary>
    public IExternalRequestStore? Requests { get; init; }
}

/// <summary>The run plane bound to Prism AI Workflow in this process (L06, section 3.3). Every call is made under the workspace as the tenant,
/// with the tenant passed explicitly where the component takes it; an instance of another tenant is answered as one that does not exist.</summary>
public sealed class InProcessRunPlane(WorkflowServices workflow, TimeProvider time, ComponentHealth? health = null) : IRunPlane, IRunEventSubscriptions
{
    private const string Name = ComponentPermissions.Workflow;

    /// <summary>How often a followed instance's events are read again until it ends. Prism AI Workflow's in-process stream has no
    /// public reader yet, so the plane reads its event log (L06, section 3.4; the interim of STATUS).</summary>
    public static readonly TimeSpan FollowInterval = TimeSpan.FromMilliseconds(250);

    /// <inheritdoc />
    public string Component => Name;

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ComponentHealth.CheckAsync(health, Name, typeof(IInstanceLauncher), ComponentHealth.OwnedByAgents, ct);

    private static ClaimsPrincipal Caller(Principal by) => ComponentCallers.For(by, Name);

    private static string Tenant(Principal by) => by.Workspace.Value;

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> StartAsync(Principal by, FlowRunStart start, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(start);
        using var scope = TenantScope.Begin(Tenant(by));
        var result = await workflow.Launcher.StartAsync(start.Workflow, start.Version, new StartInstanceRequest
        {
            Context = start.Context,
            CorrelationId = start.CorrelationId,
            InitiatorId = start.Initiator ?? by.Subject,
            MaxLifetime = start.MaxLifetime,
            ClaimImmediately = start.Interactive,
        }, Tenant(by), start.Run.Value, ct);
        return result.Kind switch
        {
            StartResultKind.Accepted or StartResultKind.Duplicate => new FlowRunStarted(result.Instance!.InstanceId, result.Kind == StartResultKind.Duplicate),
            StartResultKind.UnknownWorkflow => throw new PlaneException(new Error("workflow.unknown", $"There is no workflow '{start.Workflow}' version '{start.Version}'.", ErrorKind.NotFound)),
            _ => throw new PlaneException(new Error("workflow.invalid_context", "The start context is not what the workflow takes.", ErrorKind.Validation)
            {
                Fields = (result.Errors ?? new Dictionary<string, string[]>()).SelectMany(e => e.Value.Select(m => new FieldError(e.Key, "workflow.invalid_context", m))).ToList(),
            }),
        };
    });

    /// <inheritdoc />
    public ValueTask<FlowRunInfo?> GetAsync(Principal by, string instanceId, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
        await FindAsync(by, instanceId, ct) is { } instance ? ToStudio(instance) : null);

    private async ValueTask<WorkflowInstance?> FindAsync(Principal by, string instanceId, CancellationToken ct)
    {
        using var scope = TenantScope.Begin(Tenant(by));
        var instance = await workflow.Instances.GetAsync(instanceId, ct);
        return instance is not null && string.Equals(instance.TenantId, Tenant(by), StringComparison.Ordinal) ? instance : null;
    }

    private async ValueTask<WorkflowInstance> RequireAsync(Principal by, string instanceId, CancellationToken ct) =>
        await FindAsync(by, instanceId, ct) ?? throw PlaneErrors.NotFound("instance");

    /// <inheritdoc />
    public IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, string instanceId, long afterSequence, bool follow, CancellationToken ct) =>
        PlaneErrors.Stream(Name, ReadEventsCoreAsync(by, instanceId, afterSequence, follow, ct), ct);

    private async IAsyncEnumerable<ComponentEvent> ReadEventsCoreAsync(Principal by, string instanceId, long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        var instance = await RequireAsync(by, instanceId, ct);
        var after = afterSequence;
        while (true)
        {
            var read = new List<EventEnvelope>();
            using (TenantScope.Begin(Tenant(by)))
            {
                await foreach (var envelope in workflow.Events.ReadAsync(instanceId, after, ct).WithCancellation(ct))
                {
                    read.Add(envelope);
                }
            }

            foreach (var envelope in read)
            {
                after = Math.Max(after, envelope.Sequence);
                yield return ToStudio(envelope, instance);
            }

            if (!follow || (read.Count == 0 && instance.Status.IsTerminal()))
            {
                yield break;
            }

            if (read.Count == 0)
            {
                await Task.Delay(FollowInterval, time, ct);
            }

            instance = await RequireAsync(by, instanceId, ct);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetRequestsAsync(Principal by, string instanceId, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        var instance = await RequireAsync(by, instanceId, ct);
        var items = new List<PendingItem>();
        var open = new Dictionary<string, EventEnvelope>(StringComparer.Ordinal);
        using (TenantScope.Begin(Tenant(by)))
        {
            items.AddRange((await workflow.ApprovalStore.ListForInstanceAsync(instanceId, ct)).Where(a => a.State == ApprovalState.Pending).Select(a => ToStudio(a, instance)));

            // A request is open from its request.pending event until its request.answered one.
            await foreach (var envelope in workflow.Events.ReadAsync(instanceId, 0, ct).WithCancellation(ct))
            {
                if (envelope.EventType is not (WorkflowEventTypes.RequestPending or WorkflowEventTypes.RequestAnswered) || RequestId(envelope) is not { } requestId)
                {
                    continue;
                }

                if (envelope.EventType == WorkflowEventTypes.RequestPending)
                {
                    open[requestId] = envelope;
                }
                else
                {
                    open.Remove(requestId);
                }
            }
        }

        items.AddRange(open.Select(o => new PendingItem(o.Key, PendingKind.Question, RunOf(instance), Name)
        {
            NodeId = o.Value.ExecutorId,
            Request = JsonElement.Parse(o.Value.PayloadJson),
            RaisedAt = o.Value.OccurredAt,
        }));
        return (IReadOnlyList<PendingItem>)items.OrderBy(i => i.RaisedAt).ToList();
    });

    private static string? RequestId(EventEnvelope envelope)
    {
        using var payload = JsonDocument.Parse(envelope.PayloadJson);
        return payload.RootElement.ValueKind == JsonValueKind.Object && payload.RootElement.TryGetProperty("requestId", out var id) && id.ValueKind == JsonValueKind.String
            ? id.GetString()
            : null;
    }

    /// <inheritdoc />
    public ValueTask RespondAsync(Principal by, string instanceId, string requestId, JsonElement response, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));

        // A question of a flow's node may carry a form (await-response's schema): an answer that does not fit it is refused here, before the
        // instance moves, and the wait continues (T7.4).
        if (workflow.Requests is { } requests && await requests.GetAsync(instanceId, requestId, ct) is { RequestJson: { } question }
            && Faults(JsonElement.Parse(question), response) is [_, ..] faults)
        {
            throw PlaneErrors.Invalid("The answer does not fit the question's form: " + string.Join("; ", faults));
        }

        Check(await workflow.Control.RespondAsync(instanceId, requestId, response, Caller(by), Tenant(by), ct));
    });

    /// <summary>The faults of an answer against the form of a node's question <c>{ kind, nodeId, data: { schema } }</c>; none without a form.</summary>
    public static IReadOnlyList<string> Faults(JsonElement question, JsonElement answer)
    {
        var data = question.ValueKind == JsonValueKind.Object && question.TryGetProperty("data", out var d) ? d : question;
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("schema", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? [.. Prism.Studio.Plans.PlanSchema.Validate(schema, answer).Select(e => $"{e.Path}: {e.Message}")]
            : [];
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(query);
        using var scope = TenantScope.Begin(Tenant(by));
        IReadOnlyList<ApprovalRequest> approvals;
        if (query.Run is { } run)
        {
            var instance = await workflow.Instances.FindByIdempotencyKeyAsync(Tenant(by), run.Value, ct);
            approvals = instance is null ? [] : (await workflow.ApprovalStore.ListForInstanceAsync(instance.InstanceId, ct)).Where(a => a.State == ApprovalState.Pending).ToList();
        }
        else
        {
            approvals = await workflow.ApprovalStore.QueryPendingAsync(Tenant(by), query.Assignees, query.Limit, ct);
        }

        var items = new List<PendingItem>();
        var instances = new Dictionary<string, WorkflowInstance?>(StringComparer.Ordinal);
        foreach (var approval in approvals.Where(a => string.Equals(a.TenantId, Tenant(by), StringComparison.Ordinal)).Take(query.Limit))
        {
            if (!instances.TryGetValue(approval.InstanceId, out var instance))
            {
                instances[approval.InstanceId] = instance = await workflow.Instances.GetAsync(approval.InstanceId, ct);
            }

            // Prism-Agents' runs are instances of Prism AI Workflow too, and their tool approvals its approvals: the agent plane lists those as
            // tool approvals, so a flow's steps are listed here and a run of Prism-Agents is not listed twice.
            if (instance is not null && !IsAgentRun(instance))
            {
                items.Add(ToStudio(approval, instance));
            }
        }

        return (IReadOnlyList<PendingItem>)items;
    });

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListRequestsAsync(Principal by, ApprovalQuery query, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        // The open questions of the workspace's flows (T11.2): those of its instances that wait for input, read from the request store. A run of
        // Prism-Agents is an instance too, and its questions are the agent plane's.
        ArgumentNullException.ThrowIfNull(query);
        using var scope = TenantScope.Begin(Tenant(by));
        var items = new List<PendingItem>();
        if (workflow.Requests is not { } requests)
        {
            return (IReadOnlyList<PendingItem>)items;
        }

        var waiting = await workflow.Instances.QueryAsync(new InstanceQuery
        {
            TenantId = Tenant(by),
            Statuses = [InstanceStatus.AwaitingInput],
            Limit = Math.Clamp(query.Limit, 1, 200),
        }, ct);
        foreach (var instance in waiting.Items.Where(i => string.Equals(i.TenantId, Tenant(by), StringComparison.Ordinal) && !IsAgentRun(i)))
        {
            foreach (var request in (await requests.ListForInstanceAsync(instance.InstanceId, ct)).Where(r => r.State == ExternalRequestState.Pending))
            {
                var asked = request.RequestJson is { } json ? JsonElement.Parse(json) : default;

                // Only a question to a person: a wait for a child run, a time or an event is answered by the runtime, and an approval is the
                // approval store's.
                var kind = asked.ValueKind == JsonValueKind.Object && asked.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String
                    ? k.GetString()
                    : request.PortId?.Split(':', 2)[0];
                if (!string.Equals(kind, Prism.Studio.Nodes.NodeRequestKinds.Input, StringComparison.Ordinal))
                {
                    continue;
                }

                items.Add(new PendingItem(request.RequestId, PendingKind.Question, RunOf(instance), Name)
                {
                    NodeId = asked.ValueKind == JsonValueKind.Object && asked.TryGetProperty("nodeId", out var node) && node.ValueKind == JsonValueKind.String
                        ? node.GetString()
                        : request.PortId,
                    Request = asked,
                    RaisedAt = request.CreatedAt,
                });
            }
        }

        return (IReadOnlyList<PendingItem>)items.OrderBy(i => i.RaisedAt).Take(query.Limit).ToList();
    });

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, string approvalId, StudioApprovalDecision decision, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        ArgumentNullException.ThrowIfNull(decision);
        using var scope = TenantScope.Begin(Tenant(by));
        var result = await workflow.Approvals.ApplyDecisionAsync(approvalId, new ApprovalDecisionInput
        {
            Decision = decision.Verdict switch
            {
                ApprovalVerdict.Approve => ApprovalOutcomeKind.Approve,
                ApprovalVerdict.Reject => ApprovalOutcomeKind.Reject,
                _ => ApprovalOutcomeKind.ApproveWithModification,
            },
            Comment = decision.Reason,
            ModifiedInput = decision.Modified,
        }, Caller(by), Tenant(by), ct);
        switch (result.Kind)
        {
            case DecisionResultKind.Accepted or DecisionResultKind.QuorumPending:
                return;
            case DecisionResultKind.NotFound:
                throw PlaneErrors.NotFound("approval");
            case DecisionResultKind.AlreadyDecided:
                throw new PlaneException(StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The approval has been decided."));
            case DecisionResultKind.Forbidden:
                // Prism AI Workflow refuses for one of two reasons: the decider lacks the approver permission, or is not an assignee.
                throw by.Permissions.Contains(ApproverPermission)
                    ? new PlaneException(StudioErrors.Create(StudioErrors.InboxNotAssigned, "The approval is not assigned to the decider."))
                    : PlaneErrors.Refused(Name, ApproverPermission);
            default:
                throw PlaneErrors.Invalid(result.Detail ?? "The modification is not one the approval permits.");
        }
    });

    /// <summary>Prism AI Workflow's default approver permission (its <c>ApprovalOptions.ApproverPermission</c>).</summary>
    public const string ApproverPermission = "prism.workflow.approve";

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));
        Check(await workflow.Control.CancelAsync(instanceId, reason, Caller(by), Tenant(by), ct));
    });

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));
        Check(await workflow.Control.SuspendAsync(instanceId, reason, Caller(by), Tenant(by), ct));
    });

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));
        Check(await workflow.Control.ResumeSuspendedAsync(instanceId, reason, Caller(by), Tenant(by), ct));
    });

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> RerunAsync(Principal by, string instanceId, bool fromLastCheckpoint, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));
        var result = fromLastCheckpoint
            ? await workflow.Control.ResumeAsync(instanceId, fromCheckpointId: null, reason: "studio.rerun", Caller(by), Tenant(by), ct)
            : await workflow.Control.RestartAsync(instanceId, context: null, reason: "studio.rerun", Caller(by), Tenant(by), ct);
        Check(result);
        return new FlowRunStarted(result.Instance?.InstanceId ?? instanceId, Duplicate: false);
    });

    /// <inheritdoc />
    public ValueTask PublishEventAsync(Principal by, string topic, string? correlationKey, JsonElement payload, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        using var scope = TenantScope.Begin(Tenant(by));
        await workflow.Publisher.PublishAsync(new DomainEventMessage
        {
            MessageId = Guid.CreateVersion7(time.GetUtcNow()).ToString("N"),
            Topic = topic,
            PayloadJson = payload.GetRawText(),
            CorrelationKey = correlationKey,
            TenantId = Tenant(by),
            OccurredAt = time.GetUtcNow(),
        }, ct);
    });

    /// <inheritdoc />
    /// <remarks>Through Prism AI Workflow's broker, under the workspace as tenant (T9.4). Subscribers of one group compete where the transport
    /// supports it; where it does not, every subscriber takes each event, and the subscriber's idempotency makes that harmless.</remarks>
    public async ValueTask<IAsyncDisposable> SubscribeEventsAsync(Principal by, string topicFilter, string group, Func<FlowDomainEvent, CancellationToken, ValueTask> handler,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentException.ThrowIfNullOrWhiteSpace(topicFilter);
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        ArgumentNullException.ThrowIfNull(handler);
        if (workflow.Publisher is not IDomainEventSubscriber subscriber)
        {
            throw new PlaneException(new Error(StudioErrors.PlaneUnsupported, "This host's Prism AI Workflow delivers no events to subscribers.", ErrorKind.NotSupported));
        }

        async ValueTask<DeliveryResult> DeliverAsync(DomainEventDelivery delivery, CancellationToken token)
        {
            var message = delivery.Message;
            JsonElement payload;
            try
            {
                payload = JsonElement.Parse(message.PayloadJson);
            }
            catch (JsonException)
            {
                return DeliveryResult.DeadLetter("The payload is not JSON.");
            }

            try
            {
                await handler(new FlowDomainEvent(message.MessageId, message.Topic, payload) { CorrelationKey = message.CorrelationKey, OccurredAt = message.OccurredAt }, token);
                return DeliveryResult.Ack;
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                return DeliveryResult.Retry(failure.GetType().Name);
            }
        }

        var options = new DomainEventSubscriptionOptions { TopicFilter = topicFilter, ConsumerGroup = group, TenantId = Tenant(by), Name = group };
        try
        {
            return await subscriber.SubscribeAsync(options, DeliverAsync, ct);
        }
        catch (NotSupportedException)
        {
            return await subscriber.SubscribeAsync(options with { ConsumerGroup = null }, DeliverAsync, ct);
        }
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseInstanceAsync(Principal by, string instanceId, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (!by.Permissions.Contains("prism.workflow.erase"))
        {
            throw PlaneErrors.Refused(Name, "prism.workflow.erase");
        }

        using var scope = TenantScope.Begin(Tenant(by));
        return ToStudio(await workflow.Eraser.EraseInstanceAsync(instanceId, Tenant(by), by.Subject, ct), "instance");
    });

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, CancellationToken ct) => PlaneErrors.Call(Name, async () =>
    {
        if (!by.Permissions.Contains("prism.workflow.erase-tenant"))
        {
            throw PlaneErrors.Refused(Name, "prism.workflow.erase-tenant");
        }

        using var scope = TenantScope.Begin(Tenant(by));
        return ToStudio(await workflow.Eraser.EraseTenantAsync(Tenant(by), by.Subject, ct), "tenant");
    });

    private static ErasureReport ToStudio(ErasureResult result, string what) => result.Kind switch
    {
        ErasureResultKind.Erased => new ErasureReport(Name) { Removed = result.Removed.ToDictionary(r => r.Key, r => (long)r.Value) },
        ErasureResultKind.NotFound => throw PlaneErrors.NotFound(what),
        ErasureResultKind.Running => throw new PlaneException(new Error("workflow.running", result.Detail ?? "The instance is running.", ErrorKind.Conflict)),
        _ => throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, result.Detail ?? "The deployment's stores cannot erase.")),
    };

    /// <summary>A control result's refusal as Studio's error: the component's own code for a state it refuses in.</summary>
    private static void Check(ControlResult result)
    {
        switch (result.Kind)
        {
            case ControlResultKind.Accepted:
                return;
            case ControlResultKind.NotFound:
                throw PlaneErrors.NotFound("instance");
            case ControlResultKind.AlreadyAnswered:
                throw new PlaneException(StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The request has been answered."));
            case ControlResultKind.UnknownWorkflow:
                throw new PlaneException(new Error("workflow.unknown", result.Detail ?? "The instance's workflow is no longer registered.", ErrorKind.NotFound));
            default:
                throw new PlaneException(new Error("workflow." + Snake(result.Kind.ToString()), result.Detail ?? $"The instance cannot be changed: {result.Kind}.", ErrorKind.Conflict));
        }
    }

    private static string Snake(string pascal) =>
        string.Concat(pascal.Select((c, i) => char.IsUpper(c) && i > 0 ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    // A run graph of Prism-Agents: its workflow name is agent.<name> (Prism-Agents' design 08, section 3.2), which no artefact of Studio's has.
    private const string AgentRunPrefix = "agent.";

    private static bool IsAgentRun(WorkflowInstance instance) => instance.WorkflowName.StartsWith(AgentRunPrefix, StringComparison.Ordinal);

    private static RunId RunOf(WorkflowInstance instance) => new(instance.IdempotencyKey ?? instance.InstanceId);

    internal static FlowRunInfo ToStudio(WorkflowInstance instance) => new(instance.InstanceId, instance.WorkflowName, instance.WorkflowVersion, instance.Status.ToString())
    {
        Result = instance.ResultJson is { } json ? JsonElement.Parse(json) : null,
        TerminalReason = instance.TerminalReason,
        CreatedAt = instance.CreatedAt,
        CompletedAt = instance.CompletedAt,
        Context = instance.ContextJson is { } context ? JsonElement.Parse(context) : null,
    };

    internal static ComponentEvent ToStudio(EventEnvelope envelope, WorkflowInstance instance) =>
        new(envelope.IsStreamOnly ? null : envelope.Sequence, envelope.EventType, envelope.OccurredAt, JsonElement.Parse(envelope.PayloadJson)) { Run = RunOf(instance) };

    internal static PendingItem ToStudio(ApprovalRequest approval, WorkflowInstance instance) =>
        new(approval.ApprovalId, PendingKind.StepApproval, RunOf(instance), Name)
        {
            NodeId = approval.ExecutorId,
            Request = JsonSerializer.SerializeToElement(new
            {
                instanceId = approval.InstanceId,
                reason = approval.Reason,
                title = Proposed(approval.ProposedInputJson, "title"),
                details = Proposed(approval.ProposedInputJson, "details"),
                proposedInput = approval.ProposedInputJson is { } input ? JsonElement.Parse(input) : (JsonElement?)null,
                requiredApprovers = approval.RequiredApprovers,
                allowModification = approval.AllowModification,
            }, InProcessAgentPlane.EventJson),
            Assignees = approval.Assignees,
            RaisedAt = approval.CreatedAt,
            ExpiresAt = approval.ExpiresAt,
            OnExpiry = approval.OnExpiry.ToString(),
            Policy = approval.Reason,
            RequiredApprovers = approval.RequiredApprovers,
            SeparateFrom = approval.RequireSegregationOfDuties ? approval.InitiatorId : null,
        };

    // A property of a proposal, as a flow's approval node makes it ({ title, details }), whatever its casing.
    private static string? Proposed(string? json, string property)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var found in document.RootElement.EnumerateObject())
        {
            if (string.Equals(found.Name, property, StringComparison.OrdinalIgnoreCase) && found.Value.ValueKind == JsonValueKind.String)
            {
                return found.Value.GetString();
            }
        }

        return null;
    }
}

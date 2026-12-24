using System.Text.Json;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow.Probe;

/// <summary>One probe case's world: the shared stores, the graphs, and the processes started over them.</summary>
public sealed class ProbeRig : IAsyncDisposable
{
    private readonly List<ProbeReplica> _replicas = [];

    private ProbeRig(IReadOnlyList<ProbeRunGraph> graphs) => Graphs = graphs;

    public ProbeStores Stores { get; } = new();

    public IReadOnlyList<ProbeRunGraph> Graphs { get; }

    public ProbeRunGraph Graph => Graphs[0];

    public ProbeStepper Stepper => Stores.Stepper;

    public static ProbeRig Create(params ProbeGraphOptions[] graphs) => new([.. graphs.Select(g => new ProbeRunGraph(g))]);

    public async Task<ProbeReplica> StartReplicaAsync(string name, ReplicaOptions? options = null)
    {
        ProbeReplica replica = await ProbeReplica.StartAsync(name, Stores, Graphs, options);
        _replicas.Add(replica);
        return replica;
    }

    /// <summary>Starts a run and returns its instance id.</summary>
    public async Task<string> StartRunAsync(ProbeReplica replica, string runId, bool claimImmediately = true, string? initiator = null, ProbeRunGraph? graph = null)
    {
        StartResult result = await replica.StartRunAsync(graph ?? Graph, runId, claimImmediately, initiator);
        result.IsSuccess.Should().BeTrue($"the start of {runId} is accepted ({result.Kind})");
        return result.Instance!.InstanceId;
    }

    /// <summary>
    /// For a process without the dispatcher: claims the instance whenever it is claimable, until it reaches one of <paramref name="until"/>
    /// or a terminal status. Returns the status it ended in, or null when it stayed elsewhere past <paramref name="timeout"/>.
    /// </summary>
    public async Task<InstanceStatus?> DriveAsync(ProbeReplica replica, string instanceId, IReadOnlyCollection<InstanceStatus>? until = null, TimeSpan? timeout = null)
    {
        InstanceStatus? reached = null;
        bool ok = await ProbeStores.WaitUntilAsync(async () =>
        {
            WorkflowInstance current = await Stores.InstanceAsync(instanceId);
            if (current.Status.IsTerminal() || (until?.Contains(current.Status) ?? false))
            {
                reached = current.Status;
                return true;
            }

            if (current.Status.IsClaimable() && current.LeaseOwner is null)
            {
                await replica.TryClaimAsync(instanceId);
            }

            return false;
        }, timeout ?? TimeSpan.FromSeconds(10));
        return ok ? reached : null;
    }

    public async Task<ApprovalRequest> SingleApprovalAsync(string instanceId, Func<ApprovalRequest, bool>? where = null)
        => (await Stores.ApprovalsAsync(instanceId)).Single(a => where?.Invoke(a) ?? true);

    public static Task<DecisionResult> DecideAsync(ProbeReplica replica, string approvalId, ApprovalOutcomeKind decision, string decider = "alice",
        string? comment = null, string? modifiedJson = null, string tenant = ProbeStores.Tenant)
        => replica.Approvals.ApplyDecisionAsync(approvalId, new ApprovalDecisionInput
        {
            Decision = decision,
            Comment = comment,
            DeciderIdOverride = decider,
            ModifiedInput = modifiedJson is null ? null : JsonElement.Parse(modifiedJson)
        }, null, tenant, default).AsTask();

    public async Task<IReadOnlyList<EventEnvelope>> EventsAsync(string instanceId, string type)
        => [.. (await Stores.EventsAsync(instanceId)).Where(e => e.EventType == type)];

    public async ValueTask DisposeAsync()
    {
        foreach (ProbeReplica replica in _replicas)
        {
            try
            {
                await replica.DisposeAsync();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>The author's rule of a tool that needs approval: assignees, quorum, an expiry, reject on expiry (design 08 §4.4).</summary>
    public static ApprovalGate Rule(params string[] assignees) => new()
    {
        Mode = ExecutionMode.RequireApproval,
        Assignees = assignees.Length == 0 ? ["alice"] : assignees,
        RequiredApprovers = 1,
        Expiry = TimeSpan.FromHours(1),
        OnExpiry = ExpiryAction.Reject,
        AllowModification = true
    };

    public static ProbeToolCall Call(string callId, string tool = "refund", string arguments = """{"amount":900}""") => new(callId, tool, arguments);

    /// <summary>True when <paramref name="task"/> completes within <paramref name="timeout"/>.</summary>
    public static async Task<bool> WithinAsync(Task task, TimeSpan timeout)
    {
        try
        {
            await task.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public static JsonElement Payload(EventEnvelope e) => JsonElement.Parse(e.PayloadJson);
}

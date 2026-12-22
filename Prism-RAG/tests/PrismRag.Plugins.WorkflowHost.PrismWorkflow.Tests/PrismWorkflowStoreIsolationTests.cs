using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

/// <summary>
/// With the row-level policy on — the stores act as the application role — a store call made for one workspace neither
/// returns, changes nor claims a row of another, by any method of its contract. The rows of workspace B are written for
/// B; every call is then made for workspace A.
/// </summary>
[Trait("Category", "Security")]
public sealed class PrismWorkflowStoreIsolationTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(_now);
    private readonly string _a = WorkspaceId.New().ToString();
    private readonly string _b = WorkspaceId.New().ToString();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_instance_store__shows_changes_and_claims_nothing_of_another_workspace()
    {
        var store = new PostgresInstanceStore(database.Database, _clock);
        var theirs = await SeedInstanceAsync(store);

        using (PrismWorkflowTenantScope.Begin(_a))
        {
            (await store.GetAsync(theirs.InstanceId, Cancellation)).Should().BeNull();
            (await store.FindByIdempotencyKeyAsync(_b, theirs.IdempotencyKey!, Cancellation)).Should().BeNull();
            (await store.QueryAsync(new InstanceQuery { TenantId = _b }, Cancellation)).Items.Should().BeEmpty();
            (await store.TryTransitionAsync(theirs.InstanceId, InstanceStatus.Pending, InstanceStatus.Cancelled, null, Cancellation)).Should().BeFalse();
            (await store.UpdateAsync(theirs.InstanceId, mutation => mutation.Status = InstanceStatus.Cancelled, Cancellation)).Should().BeFalse();
            (await store.RenewLeaseAsync(theirs.InstanceId, "replica", TimeSpan.FromMinutes(1), Cancellation)).Should().BeFalse();
            (await store.ClaimAsync("replica-a", 100, TimeSpan.FromMinutes(1), _now, Cancellation)).Should().NotContain(instance => instance.TenantId == _b);
            await store.ReleaseLeaseAsync(theirs.InstanceId, "replica", Cancellation);
            Func<Task> create = () => store.CreateAsync(Request(_b), Cancellation).AsTask();
            await create.Should().ThrowAsync<Exception>("a session of one workspace cannot write a row of another");
        }

        var unchanged = await store.GetAsync(theirs.InstanceId, Cancellation);
        unchanged!.Status.Should().Be(InstanceStatus.Pending);
        unchanged.Version.Should().Be(theirs.Version);
    }

    [Fact]
    public async Task The_event_store__shows_nothing_of_another_workspace__and_writes_nothing_for_it()
    {
        var store = new PostgresEventStore(database.Database);
        var instance = $"inst_{Guid.CreateVersion7():N}";
        using (PrismWorkflowTenantScope.Begin(_b))
        {
            await store.AppendBatchAsync([Event(instance, 1, _b)], Cancellation);
        }

        using (PrismWorkflowTenantScope.Begin(_a))
        {
            (await store.QueryAsync(new EventQuery(instance), Cancellation)).Items.Should().BeEmpty();
            (await store.MaxSequenceAsync(instance, Cancellation)).Should().Be(0);
            await foreach (var _ in store.ReadAsync(instance, 0, Cancellation))
            {
                Assert.Fail("An event of another workspace was read.");
            }

            Func<Task> append = () => store.AppendBatchAsync([Event(instance, 2, _b)], Cancellation).AsTask();
            await append.Should().ThrowAsync<Exception>();
        }

        using (PrismWorkflowTenantScope.Begin(_b))
        {
            (await store.MaxSequenceAsync(instance, Cancellation)).Should().Be(1);
        }
    }

    [Fact]
    public async Task The_request_store__shows_and_answers_nothing_of_another_workspace()
    {
        var store = new PostgresExternalRequestStore(database.Database);
        var instance = $"inst_{Guid.CreateVersion7():N}";
        using (PrismWorkflowTenantScope.Begin(_b))
        {
            await store.AddAsync(new ExternalRequestRecord { InstanceId = instance, RequestId = "r1", TenantId = _b, PortId = "ask", State = ExternalRequestState.Pending, CreatedAt = _now }, Cancellation);
        }

        using (PrismWorkflowTenantScope.Begin(_a))
        {
            (await store.GetAsync(instance, "r1", Cancellation)).Should().BeNull();
            (await store.ListForInstanceAsync(instance, Cancellation)).Should().BeEmpty();
            (await store.TryAnswerAsync(instance, "r1", "1", "intruder", _now, Cancellation)).Should().BeFalse();
            await store.CancelForInstanceAsync(instance, Cancellation);
        }

        using (PrismWorkflowTenantScope.Begin(_b))
        {
            (await store.GetAsync(instance, "r1", Cancellation))!.State.Should().Be(ExternalRequestState.Pending);
        }
    }

    [Fact]
    public async Task The_approval_store__shows_and_decides_nothing_of_another_workspace()
    {
        var store = new PostgresApprovalStore(database.Database);
        var approval = new ApprovalRequest
        {
            ApprovalId = $"apr_{Guid.CreateVersion7():N}",
            InstanceId = $"inst_{Guid.CreateVersion7():N}",
            TenantId = _b,
            ExecutorId = "pay",
            State = ApprovalState.Pending,
            CreatedAt = _now,
            ExpiresAt = _now.AddHours(1),
        };
        using (PrismWorkflowTenantScope.Begin(_b))
        {
            await store.CreateAsync(approval, Cancellation);
        }

        using (PrismWorkflowTenantScope.Begin(_a))
        {
            (await store.GetAsync(approval.ApprovalId, Cancellation)).Should().BeNull();
            (await store.ListForInstanceAsync(approval.InstanceId, Cancellation)).Should().BeEmpty();
            (await store.QueryPendingAsync(_b, null, 100, Cancellation)).Should().BeEmpty();
            (await store.ClaimExpiredAsync(_now.AddDays(1), 100, Cancellation)).Should().NotContain(request => request.ApprovalId == approval.ApprovalId);
            (await store.TryRecordDecisionAsync(approval.ApprovalId, new ApprovalDecision { ApprovalId = approval.ApprovalId, DeciderId = "intruder", Outcome = ApprovalOutcomeKind.Approve, DecidedAt = _now }, ApprovalState.Approved, Cancellation)).Should().BeFalse();
            (await store.TrySetStateAsync(approval.ApprovalId, ApprovalState.Cancelled, Cancellation)).Should().BeFalse();
            (await store.GetDecisionsAsync(approval.ApprovalId, Cancellation)).Should().BeEmpty();
        }

        using (PrismWorkflowTenantScope.Begin(_b))
        {
            (await store.GetAsync(approval.ApprovalId, Cancellation))!.State.Should().Be(ApprovalState.Pending);
        }
    }

    [Fact]
    public async Task The_log_audit_and_gate_policy_stores__show_nothing_of_another_workspace()
    {
        var instances = new PostgresInstanceStore(database.Database, _clock);
        var theirs = await SeedInstanceAsync(instances);
        var logs = new PostgresLogStore(database.Database);
        var audit = new PostgresAuditStore(database.Database);
        var policies = new PostgresGatePolicyStore(database.Database);
        var gate = new ApprovalGate { Mode = ExecutionMode.RequireApproval };
        using (PrismWorkflowTenantScope.Begin(_b))
        {
            await logs.AppendAsync(new InstanceLogEntry { InstanceId = theirs.InstanceId, Sequence = 1, Level = "Error", Message = "theirs", LoggedAt = _now }, Cancellation);
            await audit.WriteAsync(new AuditEntry { Action = "instance.cancel", InstanceId = theirs.InstanceId, ActorId = "user:b", OccurredAt = _now }, Cancellation);
            await policies.SetAsync(_b, "agent/d", "v1", "pay", gate, Cancellation);
        }

        using (PrismWorkflowTenantScope.Begin(_a))
        {
            (await logs.QueryAsync(theirs.InstanceId, null, null, 100, Cancellation)).Should().BeEmpty();
            (await audit.QueryAsync(theirs.InstanceId, 100, Cancellation)).Should().BeEmpty();
            (await policies.FindAsync(_b, "agent/d", "v1", "pay", null, Cancellation)).Should().BeNull();
            (await policies.ListAsync(_b, "agent/d", "v1", Cancellation)).Should().BeEmpty();
            (await policies.RemoveAsync(_b, "agent/d", "v1", "pay", Cancellation)).Should().BeFalse();
        }

        using (PrismWorkflowTenantScope.Begin(_b))
        {
            (await policies.FindAsync(_b, "agent/d", "v1", "pay", null, Cancellation)).Should().NotBeNull();
        }
    }

    private async Task<WorkflowInstance> SeedInstanceAsync(PostgresInstanceStore store)
    {
        using (PrismWorkflowTenantScope.Begin(_b))
        {
            return await store.CreateAsync(Request(_b), Cancellation);
        }
    }

    private static CreateInstanceRequest Request(string tenant) => new()
    {
        InstanceId = $"inst_{Guid.CreateVersion7():N}",
        TenantId = tenant,
        WorkflowName = "agent/d",
        WorkflowVersion = "v1",
        IdempotencyKey = RunId.New().ToString(),
    };

    private static EventEnvelope Event(string instance, long sequence, string tenant) => new()
    {
        InstanceId = instance,
        Sequence = sequence,
        TenantId = tenant,
        EventType = WorkflowEventTypes.WorkflowStarted,
        PayloadJson = "{}",
        OccurredAt = _now,
    };
}

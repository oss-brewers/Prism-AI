using Prism.Workflows.Core;
using Prism.Workflows.Testing;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

/// <summary>A database with Prism Workflow's schema, shared by the cases of one store's contract.</summary>
public sealed class PrismWorkflowDatabaseFixture : IAsyncLifetime
{
    /// <summary>The stores' access to the database.</summary>
    public PrismWorkflowDatabase Database { get; private set; } = null!;

    /// <inheritdoc />
    public async ValueTask InitializeAsync() => Database = await PrismWorkflowServer.CreateAsync(TestContext.Current.CancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await Database.DisposeAsync();
}

// Each class runs every case of Prism Workflow's own contract for one store (OssBrewers.Prism.Workflows.Testing): the rules
// the in-memory and SQL Server stores keep, among them the plan's cases — the first instance for an idempotency key, a
// transition only from the expected state, two claimers never taking one instance, a lease renewed by its owner alone,
// an expired lease claimable; atomic batches and gap-free sequences under concurrent appends; one vote a decider and one
// closing decision; the tenant's policy before the host-wide one and an instance override before both; bounded,
// ordered log and audit queries. The case names are Prism Workflow's.

[Trait("Category", "Integration")]
public sealed class PostgresInstanceStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly InstanceStoreContract _contract = new(context => ValueTask.FromResult<IInstanceStore>(new PostgresInstanceStore(database.Database, context.Clock)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<InstanceStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

[Trait("Category", "Integration")]
public sealed class PostgresEventStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly EventStoreContract _contract = new(_ => ValueTask.FromResult<IEventStore>(new PostgresEventStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<EventStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();

    [Fact]
    public async Task A_sequence_written_twice__is_stored_after_the_last__so_the_log_stays_gap_free()
    {
        var store = new PostgresEventStore(database.Database);
        var instance = $"inst_{Guid.CreateVersion7():N}";

        await store.AppendBatchAsync([Event(instance, 1, "workflow.started"), Event(instance, 2, "superstep.started")], TestContext.Current.CancellationToken);
        await store.AppendBatchAsync([Event(instance, 2, "instance.cancelled")], TestContext.Current.CancellationToken);
        var stored = (await store.QueryAsync(new EventQuery(instance), TestContext.Current.CancellationToken)).Items;

        stored.Select(envelope => envelope.Sequence).Should().Equal(1, 2, 3);
        stored[^1].EventType.Should().Be("instance.cancelled", "a replica that took a sequence already used writes after the last event");
    }

    private static Prism.Workflows.Abstractions.EventEnvelope Event(string instance, long sequence, string type) => new()
    {
        InstanceId = instance,
        Sequence = sequence,
        EventType = type,
        PayloadJson = "{}",
        OccurredAt = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
    };
}

[Trait("Category", "Integration")]
public sealed class PostgresApprovalStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly ApprovalStoreContract _contract = new(_ => ValueTask.FromResult<IApprovalStore>(new PostgresApprovalStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<ApprovalStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

[Trait("Category", "Integration")]
public sealed class PostgresGatePolicyStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly GatePolicyStoreContract _contract = new(_ => ValueTask.FromResult<IGatePolicyStore>(new PostgresGatePolicyStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<GatePolicyStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

[Trait("Category", "Integration")]
public sealed class PostgresLogStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly LogStoreContract _contract = new(_ => ValueTask.FromResult<ILogStore>(new PostgresLogStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<LogStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

[Trait("Category", "Integration")]
public sealed class PostgresAuditStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly AuditStoreContract _contract = new(_ => ValueTask.FromResult<IAuditStore>(new PostgresAuditStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<AuditStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

[Trait("Category", "Integration")]
public sealed class PostgresExternalRequestStoreTests(PrismWorkflowDatabaseFixture database) : IClassFixture<PrismWorkflowDatabaseFixture>
{
    private readonly ExternalRequestStoreContract _contract = new(_ => ValueTask.FromResult<IExternalRequestStore>(new PostgresExternalRequestStore(database.Database)));

    public static TheoryData<string> Cases => [.. ContractCase.NamesOf<ExternalRequestStoreContract>()];

    [Theory]
    [MemberData(nameof(Cases))]
    public Task Keeps_prism_workflow_s_contract(string @case) => _contract.Cases.Named(@case).Run();
}

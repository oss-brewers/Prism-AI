using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>The saga of a workspace's life on a migrated database, with the fake planes and a clock a test moves.</summary>
internal sealed class SagaRig : IAsyncDisposable
{
    private SagaRig(string owner, NpgsqlDataSource data, bool projecting)
    {
        Owner = owner;
        Data = data;
        Source = new StudioDataSource(data);
        System = new SystemScope(new NullScopeAuditor(), Time);
        Jobs = new PostgreSqlJobQueue(Source, Time);
        Lifecycle = new WorkspaceLifecycle(Source, Jobs, System, Time);
        Policies = new PostgreSqlPolicyStore(Source, new DeploymentPolicy(), [new ProjectionVersions(Time)]);
        ContextBindings = new PostgreSqlContextBindings(Source, Time);
        IProvisioningApplier applier = projecting ? new SettingsProjector(Agents, Models, Policies, context: Context) : new ComponentProvisioningApplier(Agents, Models, Context);
        Saga = new WorkspaceSaga(Source, System, new HookedApplier(applier, this), Agents, Models, Runs, Audit, new OutboxWriter(Time), Erasures, Time,
            NullLogger<WorkspaceSaga>.Instance, Context, ContextBindings);
    }

    /// <summary>Called with the target before each apply.</summary>
    public Action<string>? BeforeApply { get; set; }

    public PostgreSqlPolicyStore Policies { get; }

    public static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");

    public static readonly Guid AnaId = new("0195f0a0-0000-7000-8000-0000000000aa");

    public FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);

    public FakeAgentPlane Agents { get; } = new();

    public FakeModelPlane Models { get; } = new();

    public FakeRunPlane Runs { get; } = new();

    /// <summary>Prism-RAG, with the tenants each binding holds (T10.1).</summary>
    public FakeContextPlane Context { get; } = new();

    public PostgreSqlContextBindings ContextBindings { get; }

    public RecordingAuditor Audit { get; } = new();

    public List<IWorkspaceErasure> Erasures { get; } = [];

    public string Owner { get; }

    public NpgsqlDataSource Data { get; }

    public StudioDataSource Source { get; }

    public SystemScope System { get; }

    public PostgreSqlJobQueue Jobs { get; }

    public WorkspaceLifecycle Lifecycle { get; }

    public WorkspaceSaga Saga { get; }

    public static async Task<SagaRig> CreateAsync(PostgreSqlFixture postgres, bool projecting = false)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        return new SagaRig(owner, NpgsqlDataSource.Create(app), projecting);
    }

    public static PlaneException Down(string component) =>
        new(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The {component} cannot be reached.") with { Details = new Dictionary<string, string> { ["plane"] = component } });

    public Task<(WorkspaceOperationView Operation, bool Created)> CreateAsync(WorkspaceId workspace) =>
        Lifecycle.CreateAsync(workspace, workspace.Value, AnaId, "user:ana", TestContext.Current.CancellationToken);

    /// <summary>Passes until nothing is left, moving the clock past every backoff between them.</summary>
    public async Task<SagaOutcome> SettleAsync(WorkspaceId workspace, int passes = 12)
    {
        var outcome = SagaOutcome.Finished;
        for (var i = 0; i < passes; i++)
        {
            outcome = await Saga.AdvanceAsync(workspace, TestContext.Current.CancellationToken);
            if (outcome.Done)
            {
                return outcome;
            }

            Time.Advance(WorkspaceSaga.MaxBackoff + TimeSpan.FromSeconds(1));
        }

        return outcome;
    }

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    public async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    public async Task<string?> StateAsync(WorkspaceId workspace) =>
        await ScalarAsync<object>($"SELECT coalesce((SELECT state FROM prism_studio.workspaces WHERE id = '{workspace.Value}'), '')") is string { Length: > 0 } s ? s : null;

    public async ValueTask DisposeAsync() => await Data.DisposeAsync();

    private sealed class HookedApplier(IProvisioningApplier inner, SagaRig rig) : IProvisioningApplier
    {
        public ValueTask<int?> ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct)
        {
            rig.BeforeApply?.Invoke(target);
            return inner.ApplyAsync(workspace, target, ct);
        }
    }

    private sealed class NullScopeAuditor : ISystemScopeAuditor
    {
        public void Opened(string reason, WorkspaceId? workspace, Kernel.Ids.UserId? user, DateTimeOffset at)
        {
        }
    }
}

/// <summary>An auditor that keeps what it is given.</summary>
internal sealed class RecordingAuditor : IStudioAuditor
{
    private readonly List<(WorkspaceId? Workspace, AuditEntry Entry)> _records = [];

    public IReadOnlyList<(WorkspaceId? Workspace, AuditEntry Entry)> Records
    {
        get
        {
            lock (_records)
            {
                return [.. _records];
            }
        }
    }

    public ValueTask RecordAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct)
    {
        lock (_records)
        {
            _records.Add((workspace, entry));
        }

        return ValueTask.CompletedTask;
    }
}

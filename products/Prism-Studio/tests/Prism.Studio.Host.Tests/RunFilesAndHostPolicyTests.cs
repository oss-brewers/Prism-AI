using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Runtime.Flows;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Lifecycle;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Host.Tests;

/// <summary>The files of runs kept durably (<c>run_blobs</c>; L05, section 4.2): a large value of a flow's state and a generated document outlive
/// the process, belong to their workspace, and go with the run by retention and with the workspace by its deletion.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunFilesTests(PostgreSqlFixture postgres)
{
    private static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_is_read_back_by_another_store_and_by_no_other_workspace()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var content = Enumerable.Range(0, 200_000).Select(i => (byte)(i % 251)).ToArray();
        const string key = "runs/run_1/variables/abc.json";

        await new PostgreSqlRunBlobStore(new StudioDataSource(data), TimeProvider.System).PutAsync(Acme, key, content, "application/json", Ct);

        // As after a restart, or on another instance: a store of its own on the same database.
        await using var other = NpgsqlDataSource.Create(app);
        var store = new PostgreSqlRunBlobStore(new StudioDataSource(other), TimeProvider.System);
        (await store.ReadAsync(Acme, key, Ct)).Should().Equal(content);
        (await store.ReadAsync(Globex, key, Ct)).Should().BeNull("a file is its workspace's");
        (await store.ReadAsync(Acme, "runs/run_1/variables/none.json", Ct)).Should().BeNull();

        // A node repeated after a recovery writes its file again under the same key.
        await store.PutAsync(Acme, key, new byte[] { 1, 2, 3 }, "application/json", Ct);
        (await store.ReadAsync(Acme, key, Ct)).Should().Equal(1, 2, 3);
        (await CountAsync(data, Acme, "SELECT count(*) FROM prism_studio.run_blobs")).Should().Be(1);
        (await CountAsync(data, Acme, "SELECT count(*) FROM prism_studio.run_blobs WHERE run_id = 'run_1' AND size_bytes = 3 AND media_type = 'application/json'")).Should().Be(1);
    }

    [Fact]
    public async Task A_file_names_its_run_and_one_too_large_is_refused()
    {
        PostgreSqlRunBlobStore.RunOf("runs/run_7/variables/abc.json").Should().Be("run_7");
        PostgreSqlRunBlobStore.RunOf("files/run_7/report/3/0/report.pdf").Should().Be("run_7", "a generated document is kept under its effect's key, which begins with its run");
        PostgreSqlRunBlobStore.RunOf("something-else").Should().BeEmpty();
        PostgreSqlRunBlobStore.RunOf("other/run_7/x").Should().BeEmpty();

        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var store = new PostgreSqlRunBlobStore(new StudioDataSource(data), TimeProvider.System);

        var refused = await FluentActions.Awaiting(() => store.PutAsync(Acme, "files/run_7/report/3/0/huge.bin", new byte[PostgreSqlRunBlobStore.MaximumBytes + 1], "application/octet-stream", Ct).AsTask())
            .Should().ThrowAsync<NodeFailedException>();
        refused.Which.Code.Should().Be(PostgreSqlRunBlobStore.TooLargeCode);
        (await CountAsync(data, Acme, "SELECT count(*) FROM prism_studio.run_blobs")).Should().Be(0);
    }

    [Fact]
    public async Task Retention_removes_the_files_of_runs_that_ended_and_keeps_those_of_a_run_that_waits()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var source = new StudioDataSource(data);
        var now = DateTimeOffset.UtcNow;
        var time = new FakeTimeProvider(now);
        var store = new PostgreSqlRunBlobStore(source, time);
        await SystemAsync(owner, $"""
            INSERT INTO prism_studio.run_links (run_id, workspace_id, component, component_ref, design_id, artefact_kind, artefact_name, artefact_version, mode, trigger, started_by_kind, started_by, started_at, final_status)
            VALUES ('run_done', 'acme', 'workflow', 'i1', gen_random_uuid(), 'flow', 'f', 'v1', 'live', 'api', 'user', 'user:ana', now(), 'completed'),
                   ('run_open', 'acme', 'workflow', 'i2', gen_random_uuid(), 'flow', 'f', 'v1', 'live', 'api', 'user', 'user:ana', now(), NULL);
            INSERT INTO prism_studio.run_children (workspace_id, child_run_id, run_id, created_at) VALUES ('acme', 'run_child', 'run_open', now() + interval '40 days');
            """);
        foreach (var run in new[] { "run_done", "run_open", "run_child", "run_unlinked" })
        {
            await store.PutAsync(Acme, $"runs/{run}/variables/a.json", new byte[] { 1 }, "application/json", Ct);
        }

        await store.PutAsync(Acme, "files/run_done/report/3/0/report.md", new byte[] { 2 }, "text/markdown", Ct);
        await store.PutAsync(Globex, "runs/run_done/variables/a.json", new byte[] { 3 }, "application/json", Ct);
        time.Advance(TimeSpan.FromDays(20));
        await store.PutAsync(Acme, "runs/run_recent/variables/a.json", new byte[] { 4 }, "application/json", Ct);

        var removed = await new AppsRetention(source, new PostgreSqlAttachmentStore(source)).ApplyAsync(Acme, new RetentionSettings { RunsDays = 30 }, now.AddDays(31), Ct);

        removed.Should().BeGreaterThanOrEqualTo(4, "the link of the run that ended, its two files, and the file no run is linked to");
        (await KeysAsync(data, Acme)).Should().BeEquivalentTo(
            ["runs/run_open/variables/a.json", "runs/run_child/variables/a.json", "runs/run_recent/variables/a.json"],
            "a run that has not ended reads its state again, and so does the run it started; a file younger than the workspace keeps runs stays");
        (await KeysAsync(data, Globex)).Should().Equal(["runs/run_done/variables/a.json"], "retention is one workspace's");
    }

    [Fact]
    public async Task A_workspaces_deletion_removes_its_runs_files()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await SystemAsync(owner, """
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at)
            VALUES ('acme', 'acme', 'deleting', gen_random_uuid(), now(), now()), ('globex', 'globex', 'active', gen_random_uuid(), now(), now())
            """);
        await using var data = NpgsqlDataSource.Create(app);
        var source = new StudioDataSource(data);
        var store = new PostgreSqlRunBlobStore(source, TimeProvider.System);
        await store.PutAsync(Acme, "runs/run_1/variables/a.json", new byte[] { 1 }, "application/json", Ct);
        await store.PutAsync(Globex, "runs/run_1/variables/a.json", new byte[] { 2 }, "application/json", Ct);

        var deleted = await WorkspaceRows.DeleteAsync(source, Acme, Ct);

        deleted.Should().Contain(("run_blobs", 1L));
        (await store.ReadAsync(Acme, "runs/run_1/variables/a.json", Ct)).Should().BeNull();
        (await store.ReadAsync(Globex, "runs/run_1/variables/a.json", Ct)).Should().Equal(2);
    }

    private static async Task<List<string>> KeysAsync(NpgsqlDataSource data, WorkspaceId workspace)
    {
        await using var tx = await new StudioDataSource(data).BeginForAsync(workspace, Ct);
        await using var read = tx.Command("SELECT key FROM prism_studio.run_blobs ORDER BY key");
        await using var reader = await read.ExecuteReaderAsync(Ct);
        var keys = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }

        return keys;
    }

    private static async Task<long> CountAsync(NpgsqlDataSource data, WorkspaceId workspace, string sql)
    {
        await using var tx = await new StudioDataSource(data).BeginForAsync(workspace, Ct);
        await using var read = tx.Command(sql);
        return (long)(await read.ExecuteScalarAsync(Ct))!;
    }

    // As the owner, in the system scope that rows of any workspace need.
    internal static async Task SystemAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, tx))
        {
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using (var command = new NpgsqlCommand(sql, connection, tx))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }
}

/// <summary>What a host with the runtime role composes for flows (L08, section 4.4; L05, section 4.2): the hosts a flow reaches are judged by the
/// workspace's policy in force, read from Studio's schema, and the files of runs are kept there.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RuntimeHostPolicyTests(PostgreSqlFixture postgres)
{
    private static readonly WorkspaceId Acme = new("acme"), Globex = new("globex");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_runtime_host_judges_hosts_by_the_workspaces_policy_and_keeps_run_files_in_postgresql()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await RunFilesTests.SystemAsync(owner, """
            INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at)
            VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now()), ('globex', 'globex', 'active', gen_random_uuid(), now(), now())
            """);
        var deployment = new DeploymentPolicy { Tools = new ToolPolicyRules { AllowedHosts = ["*.example.com"] } };
        await using (var data = NpgsqlDataSource.Create(app))
        {
            var saved = await new PostgreSqlPolicyStore(new StudioDataSource(data), deployment, [])
                .SaveAsync(Acme, new WorkspacePolicy { Tools = new ToolPolicyRules { AllowedHosts = ["api.example.com"] } }, null, "user:ada", DateTimeOffset.UtcNow, Ct);
            saved.IsSuccess.Should().BeTrue();
        }

        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[32])),
            ("Prism:Studio:Policy:Tools:AllowedHosts:0", "*.example.com"));
        builder.AddPrismStudioHost();
        await using var host = builder.Build();

        var hosts = host.Services.GetRequiredService<IFlowHostPolicy>();
        hosts.Should().BeOfType<WorkspaceFlowHostPolicy>("Studio's host never leaves the runtime pack's default, which allows every host");
        (await hosts.AllowsAsync(Acme, "api.example.com", Ct)).Should().BeTrue();
        (await hosts.AllowsAsync(Acme, "files.example.com", Ct)).Should().BeFalse("the workspace narrowed the deployment's hosts");
        (await hosts.AllowsAsync(Globex, "files.example.com", Ct)).Should().BeTrue("a workspace without a policy of its own has the deployment's");
        (await hosts.AllowsAsync(Globex, "evil.test", Ct)).Should().BeFalse();

        // The flow's HTTP node asks it, and the http tool source finds it among the host's services.
        host.Services.GetRequiredService<INodeHttp>().Should().BeOfType<GuardedNodeHttp>();
        host.Services.GetRequiredService<IRunBlobStore>().Should().BeOfType<PostgreSqlRunBlobStore>("the files of runs outlive the process");
    }

    [Fact]
    public void A_deployments_policy_that_cannot_be_read_stops_a_runtime_host() =>
        FluentActions.Invoking(() => HostCompositionTests.Builder(
                ("Prism:Studio:Host:Roles", "runtime"),
                ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=x;Username=u;Password=p"),
                ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[32])),
                ("Prism:Studio:Policy:Tools:MaxRisk", "Dangerous")).AddPrismStudioHost())
            .Should().Throw<StudioConfigurationException>().WithMessage("*Prism:Studio:Policy:Tools:MaxRisk*");
}

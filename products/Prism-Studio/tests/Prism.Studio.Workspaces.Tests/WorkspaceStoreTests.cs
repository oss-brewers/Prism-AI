using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Workspaces.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>T1.4: the database refuses a reserved or malformed slug, and the bootstrap workspace is made once.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceSlugTests(PostgreSqlFixture postgres)
{
    [Theory]
    [InlineData("default")]
    [InlineData("system")]
    [InlineData("admin")]
    [InlineData("api")]
    [InlineData("public")]
    [InlineData("ab")]
    [InlineData("Acme")]
    [InlineData("acme--x")]
    [InlineData("1acme")]
    public async Task The_database_refuses_a_reserved_or_malformed_slug(string slug)
    {
        var (owner, _) = await postgres.CreateMigratedDatabaseAsync();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, created_by, created_at, state_changed_at) VALUES (@id, 'x', gen_random_uuid(), now(), now())", connection);
        insert.Parameters.AddWithValue("id", slug);
        await FluentActions.Awaiting(() => insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).Should().ThrowAsync<PostgresException>().Where(e => e.SqlState == "23514");
    }

    [Fact]
    public async Task The_bootstrap_workspace_is_made_once_active_with_its_owner()
    {
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var data = NpgsqlDataSource.Create(app);
        var source = new StudioDataSource(data);
        var tenancy = new StudioTenancyOptions { Mode = TenancyMode.Single, SingleWorkspace = new WorkspaceId("eval") };
        var bootstrap = new SingleWorkspaceBootstrap(tenancy, source, new SystemScope(new NullAuditor(), TimeProvider.System), TimeProvider.System);
        await bootstrap.StartAsync(TestContext.Current.CancellationToken);
        await bootstrap.StartAsync(TestContext.Current.CancellationToken);
        await bootstrap.StopAsync(TestContext.Current.CancellationToken);

        using var scope = WorkspaceScope.Begin(new WorkspaceId("eval"));
        await using var tx = await source.BeginAsync(TestContext.Current.CancellationToken);
        await using var read = tx.Command("SELECT w.state, m.role, (SELECT count(*) FROM prism_studio.workspaces) FROM prism_studio.workspaces w JOIN prism_studio.workspace_members m ON m.workspace_id = w.id");
        await using var reader = await read.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        reader.GetString(0).Should().Be("active");
        reader.GetString(1).Should().Be("owner");
        reader.GetInt64(2).Should().Be(1);
    }

    [Fact]
    public async Task In_multi_mode_the_bootstrap_does_nothing()
    {
        var bootstrap = new SingleWorkspaceBootstrap(new StudioTenancyOptions(), null!, null!, TimeProvider.System);
        await bootstrap.StartAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_workspace_sees_only_its_own_row()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var insert = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme','A','active',gen_random_uuid(),now(),now()), ('globex','G','active',gen_random_uuid(),now(),now())", connection);
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await using var data = NpgsqlDataSource.Create(app);
        using var scope = WorkspaceScope.Begin(new WorkspaceId("acme"));
        await using var tx = await new StudioDataSource(data).BeginAsync(TestContext.Current.CancellationToken);
        await using var count = tx.Command("SELECT string_agg(id, ',') FROM prism_studio.workspaces");
        ((string)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be("acme");
    }

    private sealed class NullAuditor : ISystemScopeAuditor
    {
        public void Opened(string reason, WorkspaceId? workspace, Kernel.Ids.UserId? user, DateTimeOffset at)
        {
        }
    }
}

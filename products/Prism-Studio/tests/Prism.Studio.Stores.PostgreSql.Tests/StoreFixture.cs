using Npgsql;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel.Ids;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

[CollectionDefinition(PostgreSqlCollection.Name)]
public sealed class PostgreSqlDefinition : ICollectionFixture<PostgreSqlFixture>;

/// <summary>A migrated database of its own for one test, with the application login's data source and the owner's connection string.</summary>
public sealed class StoreDatabase : IAsyncDisposable
{
    private StoreDatabase(string owner, string appConnectionString, NpgsqlDataSource app)
    {
        Owner = owner;
        AppConnectionString = appConnectionString;
        App = app;
        Source = new StudioDataSource(app);
    }

    public string Owner { get; }

    public string AppConnectionString { get; }

    public NpgsqlDataSource App { get; }

    public StudioDataSource Source { get; }

    public static async Task<StoreDatabase> CreateAsync(PostgreSqlFixture postgres)
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        return new StoreDatabase(owner, app, NpgsqlDataSource.Create(app));
    }

    /// <summary>Runs SQL as the owner (the migrator's role).</summary>
    public async Task ExecuteAsOwnerAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync() => App.DisposeAsync();
}

/// <summary>A system-scope auditor that remembers what it was told.</summary>
public sealed class RecordingAuditor : ISystemScopeAuditor
{
    public List<(string Reason, WorkspaceId? Workspace)> Records { get; } = [];

    public void Opened(string reason, WorkspaceId? workspace, UserId? user, DateTimeOffset at) => Records.Add((reason, workspace));
}

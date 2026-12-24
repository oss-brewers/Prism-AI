using Npgsql;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Testcontainers.PostgreSql;

namespace Prism.Agents.Stores.PostgreSql.Tests;

/// <summary>A PostgreSQL server for <see cref="RunReaderTests"/>, started only when that class runs, migrated, with many runs of many tenants.</summary>
public sealed class ManyRunsDatabase : IAsyncLifetime
{
    public const string Tenant = "reader-tenant";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(
        Environment.GetEnvironmentVariable("PRISM_AGENTS_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine").Build();

    public string AppConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        var owner = _container.GetConnectionString();
        await MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($$"""
            CREATE ROLE reader_login LOGIN PASSWORD 'reader-password' NOBYPASSRLS;
            GRANT prism_agents_app TO reader_login;
            INSERT INTO prism_agents.sessions (tenant_id, id, entry_agent, active_agent, created_at, updated_at)
            SELECT 'other-' || (g % 50), 's' || g, 'support', 'support', now(), now() FROM generate_series(1, 40000) g;
            INSERT INTO prism_agents.runs (tenant_id, id, root_run_id, session_id, agent_name, agent_version, config_hash, limits, mode, status, status_at, host_ref, created_at)
            SELECT 'other-' || (g % 50), 'r' || g, 'r' || g, 's' || g, 'agent-' || (g % 7), '1', 'c', '{}', 'interactive',
                (ARRAY['completed', 'running', 'pending', 'failed'])[1 + g % 4], now(), 'host', now() - g * interval '1 second'
            FROM generate_series(1, 40000) g;
            INSERT INTO prism_agents.sessions (tenant_id, id, entry_agent, active_agent, created_at, updated_at)
            SELECT '{{Tenant}}', 'session-' || (g % 100), 'support', 'support', now(), now() FROM generate_series(0, 99) g;
            INSERT INTO prism_agents.runs (tenant_id, id, root_run_id, session_id, agent_name, agent_version, config_hash, limits, mode, status, status_at, host_ref, created_at)
            SELECT '{{Tenant}}', 'm' || g, 'm' || g, 'session-' || (g % 100), 'agent-' || (g % 7), '1', 'c', '{}', 'interactive',
                (ARRAY['completed', 'running', 'pending', 'failed'])[1 + g % 4], now(), 'host', now() - g * interval '1 second'
            FROM generate_series(1, 5000) g;
            ANALYZE prism_agents.runs;
            """, connection);
        await command.ExecuteNonQueryAsync();
        AppConnectionString = new NpgsqlConnectionStringBuilder(owner) { Username = "reader_login", Password = "reader-password" }.ConnectionString;
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

/// <summary>WP-3.2: listing and paging on a table of many runs use the intended indexes, asserted from the server's plan of the store's own
/// statements (the reviewed list of queries), run as the runtime role under the tenant's setting.</summary>
[Trait("Category", "Integration")]
public sealed class RunReaderTests(ManyRunsDatabase db) : IClassFixture<ManyRunsDatabase>
{
    public static TheoryData<string, string, string> Queries => new()
    {
        { "newest first", "runs_created", "" },
        { "by session", "runs_session", "session" },
        { "by status", "runs_status", "status" },
        { "by agent", "runs_agent", "agent" },
        { "a later page", "runs_created", "cursor" },
        { "by session, a later page", "runs_session", "session+cursor" },
    };

    [Theory]
    [MemberData(nameof(Queries))]
    public async Task A_list_uses_its_index_and_scans_no_table(string what, string index, string filter)
    {
        var query = new RunQuery
        {
            Limit = 50,
            Session = filter.Contains("session", StringComparison.Ordinal) ? new SessionId("session-7") : null,
            Status = filter == "status" ? RunStatus.Running : null,
            Agent = filter == "agent" ? "agent-3" : null,
            Cursor = filter.Contains("cursor", StringComparison.Ordinal) ? Cursor.Encode(DateTimeOffset.UtcNow.AddMinutes(-30), "m900") : null,
        };
        var (sql, parameters) = PostgreSqlRunStore.ListStatement(ManyRunsDatabase.Tenant, query, query.Limit);

        var plan = await PlanAsync(sql, parameters);

        plan.Should().Contain($"\"Index Name\": \"{index}\"", $"the list {what} reads {index}");
        if (filter is "" or "cursor")
        {
            plan.Should().NotContain("\"Node Type\": \"Sort\"", $"the list {what} reads in the index's order, and stops at the page");
        }

        plan.Should().NotContain("\"Node Type\": \"Seq Scan\"", $"the list {what} scans no table");
    }

    private async Task<string> PlanAsync(string sql, List<object?> parameters)
    {
        await using var connection = new NpgsqlConnection(db.AppConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var enter = new NpgsqlCommand("CALL prism_agents.enter_session($1, '')", connection, transaction))
        {
            enter.Parameters.Add(new NpgsqlParameter { Value = ManyRunsDatabase.Tenant });
            await enter.ExecuteNonQueryAsync();
        }

        await using var explain = new NpgsqlCommand("EXPLAIN (FORMAT JSON) " + sql, connection, transaction);
        foreach (var value in parameters)
        {
            explain.Parameters.Add(value as NpgsqlParameter ?? new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        return (string)(await explain.ExecuteScalarAsync())!;
    }
}

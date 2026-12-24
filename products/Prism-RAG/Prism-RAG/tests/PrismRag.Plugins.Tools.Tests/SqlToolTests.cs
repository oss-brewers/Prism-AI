using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using MySqlConnector;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Conformance;
using PrismRag.Plugins.Tools.Sql;
using PrismRag.SharedKernel.Ids;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>What the SQL tool lets run (WP-8.10, FR-AGT-022): one query; nothing that writes; a credential it can read.</summary>
[Trait("Category", "Unit")]
public sealed class SqlQueryCheckTests
{
    [Theory]
    [InlineData("SELECT * FROM orders")]
    [InlineData("  select id, name from customers where name = 'insert; drop table x' ;")]
    [InlineData("WITH recent AS (SELECT * FROM orders) SELECT count(*) FROM recent")]
    [InlineData("SELECT 1 -- delete everything\n")]
    [InlineData("/* update */ SELECT \"update\" FROM t")]
    public void A_single_query__may_run(string statement) => SqlExecutor.Problem(statement).Should().BeNull();

    [Theory]
    [InlineData("", "Give a SQL query.")]
    [InlineData("SELECT 1; SELECT 2", "Give one statement.")]
    [InlineData("DELETE FROM orders", "Only a query")]
    [InlineData("INSERT INTO t VALUES (1)", "Only a query")]
    [InlineData("WITH gone AS (DELETE FROM t RETURNING *) SELECT * FROM gone", "may not change")]
    [InlineData("SELECT * INTO copy FROM t", "may not change")]
    [InlineData("SELECT * FROM t FOR UPDATE", "may not change")]
    [InlineData("SELECT pg_sleep(100)", "may not change")]
    public void Anything_else__is_refused_with_why(string statement, string why) => SqlExecutor.Problem(statement).Should().Contain(why);

    [Fact]
    public void A_credential__names_a_driver_and_a_connection_string()
    {
        SqlCredential.Parse("""{"provider":" PostgreSQL ","connectionString":"Host=db"}""", out _)!.Provider.Should().Be("postgresql");
        SqlCredential.Parse("""{"provider":"mysql","connectionString":"Server=db"}""", out _)!.Connection().Should().BeOfType<MySqlConnection>();
        SqlCredential.Parse("""{"provider":"postgresql","connectionString":"Host=db"}""", out _)!.Connection().Should().BeOfType<NpgsqlConnection>();
        SqlCredential.Parse("""{"provider":"oracle","connectionString":"x"}""", out var unknown).Should().BeNull();
        SqlCredential.Parse("not json", out var notJson).Should().BeNull();
        SqlCredential.Parse(null, out var none).Should().BeNull();
        (unknown, notJson, none).Should().Be((none, "The database credential is not JSON.", none));
        unknown.Should().Contain("postgresql, mysql");
    }

    [Fact]
    public void Rows__are_a_Markdown_table__escaped__and_say_when_they_were_cut()
    {
        var result = new SqlResult(["name", "note"], [new Dictionary<string, object?> { ["name"] = "a|b", ["note"] = "two\nlines" }, new Dictionary<string, object?> { ["name"] = "c", ["note"] = null }], Truncated: true);

        result.Markdown().Should().Be("| name | note |\n|---|---|\n| a\\|b | two lines |\n| c |  |\n\nOnly the first 2 rows are shown.".ReplaceLineEndings());
    }

    [Fact]
    public async Task A_missing_or_unreadable_credential__is_said__and_nothing_runs()
    {
        var missing = await SqlToolProvider.RunAsync(new SqlContext(null), "SELECT 1", TestContext.Current.CancellationToken);
        var wrong = await SqlToolProvider.RunAsync(new SqlContext("{}"), "SELECT 1", TestContext.Current.CancellationToken);
        var tested = await new DatabaseCredentialTester().TestAsync("{}", TestContext.Current.CancellationToken);

        missing.Should().Be("The query did not run: no database credential is set for this tool.");
        wrong.Should().StartWith("The query did not run: A database credential is");
        tested.Succeeded.Should().BeFalse();
    }
}

/// <summary>An activation with a database credential and the tool's settings.</summary>
internal sealed class SqlContext(string? credential, object? settings = null) : ToolActivationContext
{
    public override WorkspaceId Workspace { get; } = WorkspaceId.New();

    public override RunId? Run => null;

    public override UserId? User => null;

    public override JsonElement? Settings { get; } = settings is null ? null : JsonSerializer.SerializeToElement(settings);

    public override HttpClient HttpClient => throw new InvalidOperationException("The SQL tool does not call out over HTTP.");

    public override ICodeSandbox? Sandbox => null;

    public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => new(kind == SqlToolProvider.CredentialKind ? credential : null);
}

/// <summary>A PostgreSQL and a MySQL server, each with a table of fifty orders and a function that writes.</summary>
public sealed class SqlDatabases : IAsyncLifetime
{
    /// <summary>The servers' sign-in phrase, for these tests only.</summary>
    public const string Phrase = "sql-tool-" + "test-only";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").WithPassword(Phrase).Build();
    private readonly MySqlContainer _mysql = new MySqlBuilder("mysql:8.4").WithPassword(Phrase).WithCommand("--log-bin-trust-function-creators=1").Build();

    public string Credential(string provider) => JsonSerializer.Serialize(new { provider, connectionString = provider == "mysql" ? _mysql.GetConnectionString() : _postgres.GetConnectionString() });

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _mysql.StartAsync());
        await ExecuteAsync(new NpgsqlConnection(_postgres.GetConnectionString()),
            "CREATE TABLE orders (id int PRIMARY KEY, customer text, total numeric(10,2))",
            "INSERT INTO orders SELECT n, 'customer ' || n, n * 1.5 FROM generate_series(1, 50) AS n",
            "CREATE FUNCTION forget() RETURNS int LANGUAGE sql AS 'DELETE FROM orders RETURNING 1'");
        await ExecuteAsync(new MySqlConnection(_mysql.GetConnectionString()),
            "CREATE TABLE orders (id int PRIMARY KEY, customer varchar(40), total decimal(10,2))",
            "INSERT INTO orders WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50) SELECT i, CONCAT('customer ', i), i * 1.5 FROM n",
            "CREATE FUNCTION forget() RETURNS int DETERMINISTIC MODIFIES SQL DATA BEGIN DELETE FROM orders; RETURN 1; END");
    }

    public async Task<long> CountAsync(string provider)
    {
        await using DbConnection connection = provider == "mysql" ? new MySqlConnection(_mysql.GetConnectionString()) : new NpgsqlConnection(_postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM orders";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await _mysql.DisposeAsync();
    }

    private static async Task ExecuteAsync(DbConnection connection, params string[] statements)
    {
        await using (connection)
        {
            await connection.OpenAsync();
            foreach (var statement in statements)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync();
            }
        }
    }
}

/// <summary>
/// The Execute SQL tool against real databases (WP-8.10): a query returns rows and a Markdown table; a write is refused
/// before it runs, or by the read-only transaction when a function hides it; the timeout and the row cap hold; no
/// connection string or password comes back; and a credential's connection test.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ExecuteSqlNodeTests(SqlDatabases databases) : IClassFixture<SqlDatabases>
{
    public static TheoryData<string> Providers => ["postgresql", "mysql"];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private Task<string> RunAsync(string provider, string query, object? settings = null) =>
        SqlToolProvider.RunAsync(new SqlContext(databases.Credential(provider), settings), query, Cancellation);

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task A_select__returns_its_rows__as_JSON_and_a_Markdown_table(string provider)
    {
        using var result = JsonDocument.Parse(await RunAsync(provider, "SELECT id, customer, total FROM orders WHERE id <= 3 ORDER BY id"));

        var root = result.RootElement;
        root.GetProperty("columns").EnumerateArray().Select(column => column.GetString()).Should().Equal("id", "customer", "total");
        root.GetProperty("rowCount").GetInt32().Should().Be(3);
        root.GetProperty("rows")[1].GetProperty("customer").GetString().Should().Be("customer 2");
        root.GetProperty("rows")[1].GetProperty("total").GetDecimal().Should().Be(3.0m);
        root.GetProperty("truncated").GetBoolean().Should().BeFalse();
        root.GetProperty("markdown").GetString().Should().Contain("| 2 | customer 2 | 3.00 |");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task A_write__is_refused__and_one_a_function_hides__is_stopped_by_the_read_only_transaction(string provider)
    {
        var plain = await RunAsync(provider, "DELETE FROM orders");
        var hidden = await RunAsync(provider, "SELECT forget()");

        plain.Should().StartWith("The query did not run: Only a query");
        hidden.Should().StartWith("The query did not run:").And.ContainAny("read-only", "READ ONLY");
        (await databases.CountAsync(provider)).Should().Be(50, "nothing was deleted");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task The_timeout__stops_a_long_query(string provider)
    {
        var watch = Stopwatch.StartNew();

        var answer = await RunAsync(provider, provider == "mysql" ? "SELECT count(*) FROM information_schema.columns a, information_schema.columns b, information_schema.columns c" : "SELECT count(*) FROM generate_series(1, 10000000000)", new { timeoutSeconds = 1 });

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15));
        answer.Should().StartWith("The query did not run:");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task The_row_cap__keeps_the_first_rows__and_says_so(string provider)
    {
        using var result = JsonDocument.Parse(await RunAsync(provider, "SELECT id FROM orders ORDER BY id", new { maxRows = 10 }));

        result.RootElement.GetProperty("rowCount").GetInt32().Should().Be(10);
        result.RootElement.GetProperty("truncated").GetBoolean().Should().BeTrue();
        result.RootElement.GetProperty("markdown").GetString().Should().EndWith("Only the first 10 rows are shown.");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task No_answer__holds_the_connection_string_or_the_password(string provider)
    {
        var credential = databases.Credential(provider);
        var wrongPassword = credential.Replace(SqlDatabases.Phrase, "not-the-password-at-all", StringComparison.Ordinal);
        var answers = new[]
        {
            await RunAsync(provider, "SELECT * FROM orders WHERE id = 1"),
            await RunAsync(provider, "SELECT * FROM missing_table"),
            await SqlToolProvider.RunAsync(new SqlContext(wrongPassword), "SELECT 1", Cancellation),
        };

        answers[2].Should().StartWith("The query did not run:");
        foreach (var answer in answers)
        {
            answer.Should().NotContain(SqlDatabases.Phrase).And.NotContain("not-the-password-at-all").And.NotContain("Password=", "no connection string comes back");
        }
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task The_connection_test__connects_with_a_good_credential__and_says_why_a_bad_one_fails(string provider)
    {
        var tester = new DatabaseCredentialTester();
        var credential = databases.Credential(provider);

        var good = await tester.TestAsync(credential, Cancellation);
        var bad = await tester.TestAsync(credential.Replace(SqlDatabases.Phrase, "not-the-password-at-all", StringComparison.Ordinal), Cancellation);

        (good.Succeeded, good.Message).Should().Be((true, $"Connected to the {provider} database."));
        bad.Succeeded.Should().BeFalse();
        bad.Message.Should().StartWith("Could not connect:").And.NotContain("not-the-password-at-all");
        tester.Kind.Should().Be("database");
    }
}

/// <summary>The SQL tool against <c>TCK-TOOL</c>, over a PostgreSQL container.</summary>
public sealed class SqlToolFixture : AgentToolFixture
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").WithPassword("sql-kit-" + "test-only").Build();
    private Dictionary<string, string> _credentials = [];

    public override IAgentToolProvider Provider { get; } = new SqlToolProvider();

    public override IReadOnlyDictionary<string, string> Credentials => _credentials;

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } = [new(SqlToolProvider.Name, new Dictionary<string, object?> { ["query"] = "SELECT 1 AS one, 'two' AS two" })];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } = [new(SqlToolProvider.Name, new Dictionary<string, object?> { ["query"] = "DROP TABLE orders" }), new(SqlToolProvider.Name, new Dictionary<string, object?> { ["query"] = "" })];

    public override JsonElement? Settings(string tool) => JsonSerializer.SerializeToElement(new { credential = "warehouse", maxRows = 5 });

    public override async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();
        _credentials = new Dictionary<string, string> { [SqlToolProvider.CredentialKind] = JsonSerializer.Serialize(new { provider = "postgresql", connectionString = _postgres.GetConnectionString() }) };
        await base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await _postgres.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class SqlToolConformance(SqlToolFixture fixture) : AgentToolConformanceTests<SqlToolFixture>(fixture), IClassFixture<SqlToolFixture>;

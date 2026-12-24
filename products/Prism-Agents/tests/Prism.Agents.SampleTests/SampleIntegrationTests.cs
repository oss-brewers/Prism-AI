using Npgsql;
using Testcontainers.PostgreSql;

namespace Prism.Agents.SampleTests;

/// <summary>WP-8.9, the code interpreter's real mode: Python in a container on the container provider (Docker or Podman, and the provider's
/// pinned image), with the sample's file in and a chart out.</summary>
[Trait("Category", "Integration")]
[Collection(SampleContainers.Name)]
public sealed class CodeInterpreterContainerSampleTests
{
    [Fact]
    public async Task CodeInterpreter_runs_Python_in_a_container_with_a_file_in_and_a_chart_out()
    {
        var output = (await Samples.RunAsync("CodeInterpreter", ["--container"], patience: TimeSpan.FromMinutes(5))).Succeeded();

        output.Should().Contain("Completed (container): North sold the most (160)")
            .And.Contain("  file out: chart.svg (image/svg+xml, ")
            .And.Contain("a chart of 3 bar(s)", "the program drew one bar a region");
    }
}

/// <summary>WP-8.9, the durable sample's real mode: the schemas migrated with the owner's connection, then two processes over one PostgreSQL
/// database with the runtime's login: the first starts a run that parks for approval and stops; the second finds it in the approval queue,
/// approves it, and the run finishes there.</summary>
[Trait("Category", "Integration")]
[Collection(SampleContainers.Name)]
public sealed class DurableApprovalsPostgreSqlSampleTests
{
    private const string Login = "agents_sample_login";
    private const string Password = "sample-password-for-tests";

    [Fact]
    public async Task DurableApprovals_parks_a_run_in_one_process_and_a_second_process_decides_it()
    {
        await using var database = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("PRISM_AGENTS_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine").Build();
        await database.StartAsync(TestContext.Current.CancellationToken);
        var owner = database.GetConnectionString();
        (await Samples.RunAsync("DurableApprovals", ["migrate", "--owner", owner, "--allow-insecure-transport"])).Succeeded().Should().Contain("prism_agents:").And.Contain("prism_workflow:");
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var grant = new NpgsqlCommand(
                $"CREATE ROLE {Login} LOGIN PASSWORD '{Password}' NOBYPASSRLS; GRANT prism_agents_app TO {Login}; GRANT prism_workflow_app TO {Login};", connection);
            await grant.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var app = new NpgsqlConnectionStringBuilder(owner) { Username = Login, Password = Password }.ConnectionString;
        string[] insecure = ["--Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"];

        var first = (await Samples.RunAsync("DurableApprovals", ["start", "--connection", app, .. insecure])).Succeeded();
        var second = (await Samples.RunAsync("DurableApprovals", ["decide", "--connection", app, .. insecure])).Succeeded();

        var run = System.Text.RegularExpressions.Regex.Match(first, "Run ([0-9a-f-]{36}) waits for a lead's approval").Groups[1].Value;
        run.Should().NotBeEmpty(first);
        first.Should().Contain("This process has stopped; the run waits in the database.");
        second.Should().Contain($"In the queue: refund_order {{\"order\":\"42\",\"amount\":25}} for run {run}, assigned to lead")
            .And.Contain("  approved by lead\n  Completed: Order 42: refunded 25.00.", "the second process ran the approved call and finished the run");
    }
}

/// <summary>The samples' container tests run one at a time, so that they put one container on the engine at once.</summary>
[CollectionDefinition(Name)]
public sealed class SampleContainers
{
    public const string Name = "Sample containers";
}

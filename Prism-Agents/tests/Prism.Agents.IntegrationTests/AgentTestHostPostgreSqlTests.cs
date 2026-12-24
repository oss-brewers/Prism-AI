using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-8.6: <see cref="AgentTestHost.Builder.WithPostgreSql"/> gives a test host the PostgreSQL stores, on a database of its own on the
/// server it is given, migrated and reached as a login of the runtime role; the database goes with the host.</summary>
[Trait("Category", "Integration")]
public sealed class AgentTestHostPostgreSqlTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_host_with_PostgreSql_runs_its_agents_on_a_database_of_its_own_that_goes_with_it()
    {
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped");
        string app;
        await using (var host = await AgentTestHost.Create()
            .WithPostgreSql(db.OwnerConnectionString)
            .WithModel("helper", ScriptedSteps.ToolCall("find_order", new { number = "42" }), ScriptedSteps.Answer("It shipped."))
            .WithTool(find)
            .WithAgent("support", a => a.WithInstructions("Find orders.").UseModel("scripted/helper").AddTool(find, ToolRisk.ReadOnly))
            .BuildAsync(Ct))
        {
            var run = await host.RunAsync("support", "Where is 42?", Ct);
            run.ShouldHaveEndedWith(RunEndReason.Completed).ShouldHaveCalled("find_order", new { number = "42" });
            app = host.PostgreSqlConnectionString!;
            app.Should().NotBeNull().And.NotContain("Username=postgres", "the stores connect as a login of the runtime role");
            await using var stores = PostgresFixture.StoresOver(app);
            var record = await stores.Runs.GetAsync(host.Tenant, run.Result.Run, Ct);
            (record!.Status, record.StepCount).Should().Be((RunStatus.Completed, 2));
        }

        var database = new Npgsql.NpgsqlConnectionStringBuilder(app).Database;
        (await PostgresFixture.ScalarAsync(db.OwnerConnectionString, "SELECT count(*) FROM pg_database WHERE datname = $1", database!)).Should().Be(0L);
    }
}

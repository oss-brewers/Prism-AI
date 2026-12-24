using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Testing;
using Prism.Agents.Tools;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-1.8: the run host and the stepper on the PostgreSQL stores (design 08, section 2: the in-process host works with either set of
/// stores). A run with several messages in a step commits them with their ordinals, under the unique key (tenant, run, step, ordinal) of
/// <c>session_messages</c>; a run that waits for an approval writes its decision (T2) and resumes; the result is built from the journal.</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlRunHostTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_executes_end_to_end_on_the_PostgreSQL_stores_and_each_message_of_a_step_has_its_ordinal()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var find = new FakeTool("find_order", "Finds an order.").Returns("order 42: shipped on Monday", "order 43: in the warehouse");
        await using var host = await HostAsync(stores, find, [
            ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("find_order", new { number = "43" }, "c2")),
            ScriptedSteps.Answer("42 shipped; 43 is in the warehouse.").WithUsage(40, 9),
        ]);

        var events = new List<RunEvent>();
        await foreach (var e in host.Runner.RunStreamingAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where are 42 and 43?")] }, Ct))
        {
            events.Add(e);
        }

        var run = events[0].Run;
        var record = await stores.Runs.GetAsync(host.Tenant, run, Ct);
        (record!.Status, record.EndReason, record.StepCount, record.Output).Should().Be((RunStatus.Completed, RunEndReason.Completed, 2, "42 shipped; 43 is in the warehouse."));
        find.Calls.Should().HaveCount(2);
        var ordinals = await OrdinalsAsync(owner, run);
        ordinals.Should().Equal([(-1, 0), (0, 0), (0, 1), (1, 0)], "the input, then the step's assistant and tool messages with ordinals 0 and 1, then the answer");
        events.Where(e => !e.IsTransient).Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, events.Count(e => !e.IsTransient)).Select(i => (long)i));
        var result = await (await host.Runner.AttachAsync(host.Tenant, run, Ct)).WaitAsync(Ct);
        (result.Steps, result.Usage.ModelCalls, result.Messages.Count).Should().Be((2, 2, 3));
    }

    [Fact]
    public async Task A_run_that_waits_for_an_approval_resumes_on_the_PostgreSQL_stores()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        var refund = new FakeTool("refund_order", "Refunds an order.").Returns("refunded");
        await using var host = await HostAsync(stores, refund, [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            approval: true);
        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Refund 42.")] }, Ct);
        var hostPort = host.Services.GetRequiredService<IRunHost>();

        RunHostState? state = null;
        for (var i = 0; i < 400 && state?.Status != RunStatus.WaitingForApproval; i++)
        {
            await Task.Delay(25, Ct);
            state = await hostPort.GetStateAsync(handle.Tenant, handle.Id, Ct);
        }

        state!.Status.Should().Be(RunStatus.WaitingForApproval);
        (await stores.Runs.GetAsync(handle.Tenant, handle.Id, Ct))!.Status.Should().Be(RunStatus.WaitingForApproval, "the record follows the host");
        await handle.DecideAsync(state.Pending[0].RequestId, Hosting.ApprovalOutcome.Approve("user:ana"), Ct);
        var result = await handle.WaitAsync(Ct);

        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Refunded."));
        refund.Calls.Should().ContainSingle();
        var step = (await stores.Journal.ReadAsync(handle.Tenant, handle.Id, 0, Ct)).Step;
        step!.Calls.Single().Should().Match<ToolCallView>(c => c.Decision == ToolDecisionKind.Approved && c.DecidedBy == "user:ana" && c.State == ToolCallState.Completed);
    }

    private static Task<AgentTestHost> HostAsync(PostgreSqlStores stores, FakeTool tool, Prism.Gateway.Testing.ScriptedResponse[] script, bool approval = false) =>
        AgentTestHost.Create()
            .WithModel("helper", script)
            .WithTool(tool)
            .WithAgent("support", a =>
            {
                a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").AddTool(tool, approval ? ToolRisk.StateChanging : ToolRisk.ReadOnly);
                if (approval)
                {
                    a.RequireApproval(r => r.ForTool(tool.Name).AssignTo("group:support-leads"));
                }
            })
            .WithServices(s =>
            {
                s.AddSingleton(stores.Runs);
                s.AddSingleton(stores.Journal);
                s.AddSingleton(stores.Sessions);
                s.AddSingleton(stores.Tenants);
                s.AddSingleton(stores.Audit);
                s.AddSingleton(stores.Files);
                s.AddSingleton(stores.AgentVersions);
            })
            .BuildAsync(Ct);

    private static async Task<List<(int Step, int Ordinal)>> OrdinalsAsync(string owner, RunId run)
    {
        await using var connection = new Npgsql.NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT coalesce(step_index, -1), ordinal FROM prism_agents.session_messages WHERE run_id = $1 ORDER BY seq", connection);
        command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = run.Value });
        var rows = new List<(int, int)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        }

        return rows;
    }
}

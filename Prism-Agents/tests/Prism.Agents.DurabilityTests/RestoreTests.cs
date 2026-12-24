using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Npgsql;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using IAuditStore = Prism.Agents.Storage.IAuditStore;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-9.3 (NFR-REL-4, STO-8; design 11, section 13; design 13, section 10, "Restore"): the drill of
/// <c>docs/operations/backup-and-restore.md</c>. Two host processes run on PostgreSQL; runs park on approvals and questions, and while their
/// decisions are being applied a backup is taken with <c>pg_dump</c> in the server's container; the deployment is then lost, and the dump is
/// restored with <c>pg_restore</c> into a new database, which <c>migrate</c> finds current. A process started on the restored database starts;
/// the audit chain verifies; the two schemas agree, run for instance; every run that was in flight at the backup resumes and ends with its
/// result once its requests are answered again; and no tool call whose result the backup holds runs again.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class RestoreTests(PostgresServer server)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_backup_taken_under_load_restores_into_a_database_whose_runs_resume_and_whose_audit_chain_verifies()
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var gateways = new List<IAsyncDisposable>();
        try
        {
            var compose = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
            var live = (PostgreSqlBackend)await server.NewBackendAsync();
            string dump;
            var runs = new List<RunId>();
            await using (var rig = new DurableRig(live))
            {
                var a = await rig.StartAsync("a", compose);
                await rig.StartAsync("b", compose);

                // The load: runs that park on an approval or a question, and one that ends at once.
                for (var i = 0; i < 6; i++)
                {
                    runs.Add(await StartAsync(a, i % 3 == 2 ? ReferenceScenarios.Question : ReferenceScenarios.LookUpThenRefund));
                }

                runs.Add(await StartAsync(a, ReferenceScenarios.OneTool));
                foreach (var run in runs.Take(6))
                {
                    await StateAsync(a, run, s => s is { Pending.Count: > 0 });
                }

                // The backup is taken while the decisions are being applied, so that runs are between their steps at its instant.
                var deciding = Task.Run(async () =>
                {
                    foreach (var run in runs.Take(6))
                    {
                        await AnswerAsync(a, run);
                        await Task.Delay(30, CancellationToken.None);
                    }
                }, CancellationToken.None);
                await Task.Delay(40, Ct);
                dump = await server.BackupAsync(live);
                await deciding;

                // The deployment is lost.
                foreach (var lost in rig.Processes)
                {
                    await lost.KillAsync();
                }
            }

            var restored = await server.RestoreAsync(dump);
            var effectsBefore = ledger.Effects.Count;

            // The procedure: migrate finds the restored database current, then the hosts start on it.
            (await MigrationRunner.MigrateAsync(restored.OwnerConnectionString, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, Ct)).Applied.Should().BeEmpty("the backup holds the schema at its version");
            await new WorkflowMigrator(restored.OwnerConnectionString).MigrateAsync();
            var recorded = await RecordedCallsAsync(restored.OwnerConnectionString);
            (await OrphansAsync(restored.OwnerConnectionString)).Should().BeEmpty("the two schemas agree: a run in flight has its instance, and an instance its run");

            await using var after = new DurableRig(restored);
            var process = await after.StartAsync("restored", compose);
            (await process.Get<IAuditStore>().VerifyAsync(ReferenceScenarios.Tenant, AuditRange.All, Ct)).Intact.Should().BeTrue("the audit chain verifies up to the backup");

            var ends = new List<RunRecord>();
            foreach (var run in runs)
            {
                ends.Add(await EndedAsync(process, run));
            }

            ends.Should().OnlyContain(r => r.Status == RunStatus.Completed, string.Join("; ", ends.Select(r => $"{r.Id} {r.Status} {r.Error?.Code}")));
            ends.Where(r => r.Status != RunStatus.Completed).Should().OnlyContain(r => r.Error != null, "a run that does not complete ends with a clear reason");
            var repeated = ledger.Effects.Skip(effectsBefore).Where(e => recorded.Contains((e.Run, e.CallId))).ToList();
            repeated.Should().BeEmpty("a call whose result the backup holds is not run again");
            (await process.Get<IAuditStore>().VerifyAsync(ReferenceScenarios.Tenant, AuditRange.All, Ct)).Intact.Should().BeTrue("the chain goes on from the restored head");
        }
        finally
        {
            foreach (var gateway in gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }

    private static async Task<RunId> StartAsync(DurableProcess process, string scenario) => (await process.Get<IAgentRunner>().StartAsync(new RunRequest
    {
        Agent = "support",
        Input = [new ChatMessage(ChatRole.User, scenario)],
        User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
    }, Ct)).Id;

    private static Task<RunHostState> StateAsync(DurableProcess process, RunId run, Func<RunHostState?, bool> until) =>
        ScriptedHostStates.UntilAsync(() => process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, Ct).AsTask(), until)!;

    // Answers each request of a parked run: an approver approves, and the user answers a question with "42".
    private static async Task AnswerAsync(DurableProcess process, RunId run)
    {
        var state = await process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, Ct);
        foreach (var request in state?.Pending ?? [])
        {
            var control = process.Get<IRunControl>();
            try
            {
                if (request.Kind == PendingRequestKind.Input)
                {
                    await control.AnswerAsync(Callers.Of(ReferenceScenarios.User, []), run, request.RequestId, JsonElement.Parse("\"42\""), Ct);
                }
                else
                {
                    await control.DecideAsync(Callers.Of(ReferenceScenarios.Approver), run, request.RequestId, ApprovalOutcome.Approve(ReferenceScenarios.Approver), Ct);
                }
            }
            catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunAlreadyAnswered)
            {
            }
        }
    }

    // The run's end on the restored database; a request it waits on again is answered again, as its approver or user would after a restore.
    private static async Task<RunRecord> EndedAsync(DurableProcess process, RunId run)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(Patience);
        while (true)
        {
            if (await process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, patience.Token) is { IsTerminal: true } record)
            {
                return record;
            }

            if (await process.Host.GetStateAsync(ReferenceScenarios.Tenant, run, patience.Token) is { Pending.Count: > 0 })
            {
                await AnswerAsync(process, run);
            }

            await Task.Delay(50, patience.Token);
        }
    }

    // The tool calls whose result the restored journal holds.
    private static async Task<HashSet<(string Run, string CallId)>> RecordedCallsAsync(string owner)
    {
        var calls = new HashSet<(string, string)>();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT run_id, call_id FROM prism_agents.run_tool_calls WHERE state IN ('completed', 'failed')", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            calls.Add((reader.GetString(0), reader.GetString(1)));
        }

        return calls;
    }

    // What one schema has that the other lacks: a run in flight without an instance, or an instance of a run graph without its run. A record
    // behind its instance's end is the projection's lag, which the projector closes (design 08, section 3.6), not a disagreement.
    private static async Task<List<string>> OrphansAsync(string owner)
    {
        var orphans = new List<string>();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT 'run without instance: ' || r.id FROM prism_agents.runs r
             WHERE r.status NOT IN ('completed', 'failed', 'cancelled')
               AND NOT EXISTS (SELECT 1 FROM prism_workflow.instances i WHERE i.tenant_id = r.tenant_id AND i.idempotency_key = r.id)
            UNION ALL
            SELECT 'instance without run: ' || i.instance_id FROM prism_workflow.instances i
             WHERE i.workflow_name LIKE 'agent.%'
               AND NOT EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = i.tenant_id AND r.id = i.idempotency_key)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            orphans.Add(reader.GetString(0));
        }

        return orphans;
    }
}

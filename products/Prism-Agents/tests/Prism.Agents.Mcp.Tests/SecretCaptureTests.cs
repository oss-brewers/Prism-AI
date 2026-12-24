using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using static Prism.Agents.Mcp.Tests.McpRig;

namespace Prism.Agents.Mcp.Tests;

/// <summary>WP-2.7 (with the cases WP-3.7 moved here), SEC-4: a server's credential appears in no log line, event, journal row, session message,
/// audit record, trace attribute or error of a run whose agent calls the server, the call of a tool that returns the credential itself and a
/// failing call included. The credential is fetched from the secret provider when the connection is made and revealed into that connection's
/// headers alone; what a tool returns is masked of it before it is recorded. The class gains cases in WP-9.4.</summary>
[Trait("Category", "Security")]
public sealed class SecretCaptureTests
{
    private const string Secret = "default-token-7c1f";

    [Fact]
    public async Task A_servers_credential_appears_in_no_log_event_journal_row_audit_record_trace_or_error()
    {
        var traces = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => traces.Enqueue(a.DisplayName + " " + string.Join(" ", a.TagObjects.Select(t => $"{t.Key}={t.Value}")) + " "
                + string.Join(" ", a.Events.Select(e => e.Name + string.Join(",", e.Tags.Select(t => $"{t.Key}={t.Value}"))))),
        };
        ActivitySource.AddActivityListener(listener);
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.ToolCall("test__header", null, "c1"), ScriptedSteps.ToolCall("test__fail", null, "c2"), ScriptedSteps.Answer("Done."))
            .WithAgent("support", a => a.WithInstructions("You help with orders.").UseModel("scripted/helper").AddTools(provider))
            .WithServices(s => s.AddLogging(l => l.AddProvider(rig.Log).SetMinimumLevel(LogLevel.Trace)))
            .BuildAsync(Ct);

        var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Who am I?")] }, Ct);
        var events = new StringBuilder();
        await foreach (var e in handle.ReadEventsAsync(0, Ct))
        {
            events.AppendLine(JsonSerializer.Serialize(e, e.GetType()));
        }

        var result = await handle.WaitAsync(Ct);

        rig.Server.Authorizations.Should().Contain("Bearer " + Secret, "the server received the credential");
        result.Status.Should().Be(RunStatus.Completed);
        var journal = host.Services.GetRequiredService<IStepJournal>();
        var rows = new StringBuilder();
        for (var step = 0; step < result.Steps; step++)
        {
            foreach (var call in (await journal.ReadAsync(host.Tenant, result.Run, step, Ct)).Step!.Calls)
            {
                rows.AppendLine(JsonSerializer.Serialize(call));
            }
        }

        rows.ToString().Should().Contain("test__header").And.Contain("The tool broke.", "the rows were read");
        var session = new StringBuilder();
        await foreach (var message in host.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(host.Tenant, handle.Session, MessageRange.All, Ct))
        {
            session.AppendLine(message.ToChatMessage().Text).AppendLine(JsonSerializer.Serialize(message.ToChatMessage().Contents.OfType<FunctionResultContent>().Select(r => r.Result?.ToString())));
        }

        var audit = string.Join("\n", (await McpClientTests.ReadAllAsync(host.Services.GetRequiredService<IAuditStore>(), host.Tenant))
            .Concat(await McpClientTests.ReadAllAsync(rig.Services.GetRequiredService<IAuditStore>(), host.Tenant)).Select(r => JsonSerializer.Serialize(r)));
        var sinks = new Dictionary<string, string>
        {
            ["log"] = string.Join("\n", rig.Log.Lines),
            ["events"] = events.ToString(),
            ["journal"] = rows.ToString(),
            ["session"] = session.ToString(),
            ["audit"] = audit,
            ["traces"] = string.Join("\n", traces),
            ["result"] = JsonSerializer.Serialize(new { result.Output, Error = result.Error?.ToString(), Messages = result.Messages.Select(m => m.Text) }),
            ["model requests"] = string.Join("\n", host.Model("helper").Requests.SelectMany(r => r.Messages).Select(m => m.Text + JsonSerializer.Serialize(m.Contents.OfType<FunctionResultContent>().Select(c => c.Result?.ToString())))),
        };
        foreach (var (sink, text) in sinks)
        {
            text.Should().NotContain(Secret, $"the credential appears in no {sink}");
        }
    }

    /// <summary>WP-9.7 (the sweep that WP-9.4 left open, design 13, section 8): the sinks a run leaves on disk, a cassette recorded from it and an
    /// export of the tenant's audit chain, and the error a failing call leaves for a crash report, hold no credential. A memory dump of a process
    /// is out of reach: a credential is in memory while it is in use (the record of WP-9.4, residual risk).</summary>
    [Fact]
    public async Task A_servers_credential_appears_in_no_cassette_audit_export_or_crash_report()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();
        var cassette = new AgentCassette();
        var file = Path.Combine(Path.GetTempPath(), $"prism-agents-cassette-{Guid.NewGuid():N}.json");
        try
        {
            await using (var host = await AgentTestHost.Create()
                .WithModel("helper", ScriptedSteps.ToolCall("test__header", null, "c1"), ScriptedSteps.ToolCall("test__fail", null, "c2"), ScriptedSteps.Answer("Done."))
                .WithAgent("support", a => a.WithInstructions("You help with orders.").UseModel("scripted/helper").AddTools(provider))
                .WithCassette(cassette, CassetteMode.Record)
                .BuildAsync(Ct))
            {
                var handle = await host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Who am I?")] }, Ct);
                var result = await handle.WaitAsync(Ct);
                result.Status.Should().Be(RunStatus.Completed);
                rig.Server.Authorizations.Should().Contain("Bearer " + Secret, "the server received the credential");

                // A cassette that met a secret refuses to be written; one that is written holds none.
                try
                {
                    await host.SaveCassetteAsync(file, Ct);
                }
                catch (InvalidOperationException refused)
                {
                    refused.Message.Should().NotContain(Secret);
                }

                if (File.Exists(file))
                {
                    (await File.ReadAllTextAsync(file, Ct)).Should().NotContain(Secret, "the credential appears in no cassette");
                }

                cassette.ToJson().Should().NotContain(Secret, "the credential appears in no cassette, written or not");

                foreach (var store in new[] { host.Services.GetRequiredService<IAuditStore>(), rig.Services.GetRequiredService<IAuditStore>() })
                {
                    using var export = new MemoryStream();
                    await Audit.AuditExport.WriteAsync(store, host.Tenant, AuditRange.All, export, TimeProvider.System, Ct);
                    Encoding.UTF8.GetString(export.ToArray()).Should().NotContain(Secret, "the credential appears in no audit export");
                }

                using (var run = new MemoryStream())
                {
                    (await Audit.AuditExport.WriteAsync(host.Services.GetRequiredService<IAuditStore>(), host.Tenant, AuditRange.All, run, TimeProvider.System, Ct))
                        .Should().NotBeNull();
                    Encoding.UTF8.GetString(run.ToArray()).Should().Contain("tool.call", "the export holds the run's records");
                }

                // What a crash report of the host would print of the failed call: the step's recorded failure and the run's error, in full.
                var journal = host.Services.GetRequiredService<IStepJournal>();
                var failures = new StringBuilder();
                for (var step = 0; step < result.Steps; step++)
                {
                    foreach (var call in (await journal.ReadAsync(host.Tenant, result.Run, step, Ct)).Step!.Calls)
                    {
                        failures.AppendLine(call.ToString());
                    }
                }

                failures.Append(result.Error?.ToString()).ToString().Should().NotContain(Secret, "the credential appears in no crash report");
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task An_error_of_a_connection_names_no_credential()
    {
        await using var rig = await StartAsync();
        var provider = await rig.ProviderAsync();
        var header = await rig.FunctionAsync(provider, "test__header");
        await rig.Server.DisposeAsync();
        foreach (var client in rig.Pool.ClientsOf(Tenancy.TenantId.Default))
        {
            await client.DisposeAsync();
        }

        var failure = await FluentActions.Awaiting(() => rig.InvokeAsync(header)).Should().ThrowAsync<Tools.ToolException>();

        failure.Which.ToString().Should().NotContain(Secret);
        string.Join("\n", rig.Log.Lines).Should().NotContain(Secret);
    }
}

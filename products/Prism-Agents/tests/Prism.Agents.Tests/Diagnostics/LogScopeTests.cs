using System.Reflection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Diagnostics;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: logs (design 11, section 4; OBS-3, TEN-10): every record written while a run's steps run carries its tenant, run, session,
/// step and agent from the scope; the event ids of Prism-Agents' messages are unique and stable (<c>Snapshots/log-events.txt</c>).</summary>
[Trait("Category", "Component")]
public sealed class LogScopeTests
{
    [Fact]
    public async Task Every_log_line_of_a_run_carries_tenant_run_step_and_agent()
    {
        var logs = new LogCapture();
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.WithServices(LogCapture.Into(logs)), runHost: true);
        var before = logs.Records.Count;

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);
        await WaitUntilAsync(() => logs.Records.Any(r => r.EventId.Id == 1003 && r.Message.Contains("end", StringComparison.Ordinal)));

        var records = logs.Records.Skip(before).Where(r => r.Category.StartsWith("Prism.Agents", StringComparison.Ordinal)).ToList();
        records.Select(r => r.EventId.Id).Should().Contain([1001, 1002, 1003, 1004, 1101], "the steps, the tool call, the rest and the end are logged");
        foreach (var record in records)
        {
            record.Scope.Should().Contain(Attributes.TenantId, rig.Host.Tenant.Value, record.Message)
                .And.Contain(Attributes.RunId, result.Run.Value)
                .And.Contain(Attributes.AgentName, "support")
                .And.ContainKey(Attributes.SessionId)
                .And.ContainKey(Attributes.Step);
        }
    }

    [Fact]
    public void Event_identifiers_are_unique_and_stable()
    {
        var messages = typeof(PrismAgentsTelemetry).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(m => (Method: m, Attribute: m.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(m => m.Attribute is not null)
            .Select(m => $"{m.Attribute!.EventId} {m.Attribute.EventName ?? m.Method.Name} {m.Attribute.Level}")
            .Order(StringComparer.Ordinal)
            .ToList();

        messages.Select(m => m.Split(' ')[0]).Should().OnlyHaveUniqueItems("an alert matches on an event id");
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Snapshots", "log-events.txt")).Where(l => l.Length > 0 && !l.StartsWith('#'));
        messages.Should().Equal(expected, "the event ids are stable: a change is a change of the committed list");
    }

    [Fact]
    public void The_scope_of_a_run_names_its_tenant_run_session_agent_and_step()
    {
        var run = new Prism.Agents.Storage.RunRecord
        {
            Tenant = new Prism.Agents.Tenancy.TenantId("acme"),
            Id = RunId.New(TimeProvider.System),
            RootRun = RunId.New(TimeProvider.System),
            Session = SessionId.New(TimeProvider.System),
            AgentName = "support",
            ActiveAgent = "billing",
            AgentVersion = "1",
            ConfigHash = "h",
            Limits = RunLimits.Default,
            StatusAt = DateTimeOffset.UnixEpoch,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };

        var scope = RunLogScope.Of(run, 3);

        scope.Select(p => p.Key).Should().Equal(Attributes.TenantId, Attributes.RunId, Attributes.SessionId, Attributes.AgentName, Attributes.Step);
        (scope.Count, scope[3].Value, scope[4].Value).Should().Be((5, "billing", 3));
        scope.ToString().Should().Contain("prism.tenant.id=acme").And.Contain("prism.step=3");
        RunLogScope.Of(run, null).Should().HaveCount(4);
    }
}

using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: the tenant in telemetry (design 11, sections 1 and 4; TEN-10, SUITE-OBS-2): each span and log record of a run names its
/// tenant, and two tenants' runs never share a trace: a run joins its caller's trace, and is a trace of its own when its caller has none.</summary>
[Trait("Category", "Component")]
public sealed class TelemetryTenantTests
{
    [Fact]
    public async Task Each_span_and_log_of_a_run_names_its_tenant()
    {
        using var spans = new SpanCapture();
        var logs = new LogCapture();
        await using var rig = await RigAsync([Runtime.RunEndReasonTests.Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.WithServices(LogCapture.Into(logs)), runHost: true);

        var result = await rig.Host.Runner.RunAsync(Hosting.Hosts.Request(), Ct);

        var all = await TraceShapeTests.SpansAsync(spans, result.Run, s => s.Any(a => a.OperationName == Spans.Run));
        all.Where(a => a.Source.Name == Prism.Agents.Diagnostics.PrismAgentsTelemetry.Name).Should().NotBeEmpty()
            .And.OnlyContain(a => Equals(a.GetTagItem(Attributes.TenantId), rig.Host.Tenant.Value), "every span of Prism-Agents names the tenant");
        logs.Records.Where(r => r.Category == Prism.Agents.Diagnostics.AgentLog.Category).Should().NotBeEmpty()
            .And.OnlyContain(r => Equals(r.Scope.GetValueOrDefault(Attributes.TenantId), rig.Host.Tenant.Value));
    }

    [Fact]
    public async Task Two_tenants_runs_never_share_a_trace()
    {
        using var spans = new SpanCapture();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedSteps.Answer("One.") with { Repeat = true })
            .WithAgent("support", a => a.WithInstructions("You help.").UseModel("scripted/helper"))
            .WithServices(s => s.AddSingleton(TenantResolvers.FromClaim("tenant")))
            .BuildAsync(Ct);
        var tenants = host.Services.GetRequiredService<ITenantStore>();
        var results = new List<RunResult>();
        foreach (var tenant in new[] { "acme", "globex" })
        {
            await tenants.CreateAsync(new TenantId(tenant), new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
            results.Add(await host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Hello")], Caller = Runtime.RunHosts.Caller(tenant) }, Ct));
        }

        var traces = new List<System.Diagnostics.ActivityTraceId>();
        foreach (var result in results)
        {
            var all = await TraceShapeTests.SpansAsync(spans, result.Run, s => s.Any(a => a.OperationName == Spans.Run));
            all.Where(a => a.Source.Name == Prism.Agents.Diagnostics.PrismAgentsTelemetry.Name).Select(a => a.GetTagItem(Attributes.TenantId)).Distinct().Should().ContainSingle();
            var run = all.First(a => a.OperationName == Spans.Run);
            run.ParentSpanId.Should().Be(default(System.Diagnostics.ActivitySpanId), "a run started by a caller with no trace is a trace of its own");
            traces.Add(run.TraceId);
        }

        traces.Should().OnlyHaveUniqueItems("two tenants' runs never share a trace");
    }
}

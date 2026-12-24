using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Prism.Agents.Diagnostics;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.2: the health checks (design 11, section 7; OBS-7). Readiness reflects the required dependencies only; an optional one degrades
/// and never takes the instance out of rotation; every check has a time limit; and no description holds a secret.</summary>
[Trait("Category", "Component")]
public sealed class HealthCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Healthy_when_all_are_up()
    {
        await using var host = await HostAsync();
        var health = host.Services.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(Ct);

        report.Status.Should().Be(HealthStatus.Healthy);
        report.Entries.Keys.Should().BeEquivalentTo(["prism-agents-live", "prism-agents-stores", "prism-agents-run-host", "prism-agents-tenant-deletions", "prism-agents-sandbox"]);
        (await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct)).Entries.Keys.Should().BeEquivalentTo(["prism-agents-stores", "prism-agents-run-host", "prism-agents-tenant-deletions"]);
        (await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Live), Ct)).Entries.Keys.Should().Equal("prism-agents-live");
    }

    [Fact]
    public async Task Unready_when_a_required_dependency_is_down()
    {
        await using var host = await HostAsync(s => s.AddSingleton<IComponentHealthCheck>(new StubCheck("prism-agents-stores", required: true, HealthCheckResult.Unhealthy("The database of the stores did not answer."))));
        var health = host.Services.GetRequiredService<HealthCheckService>();

        var ready = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);
        var live = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Live), Ct);

        ready.Status.Should().Be(HealthStatus.Unhealthy, "a component's check replaces the engine's check of its name");
        ready.Entries["prism-agents-stores"].Description.Should().Be("The database of the stores did not answer.");
        live.Status.Should().Be(HealthStatus.Healthy, "liveness depends on no other service, so the orchestrator does not restart for an outage");
    }

    [Fact]
    public async Task Degraded_not_unready_when_an_optional_component_is_down()
    {
        var sandbox = new FakeSandboxProvider { Health = new SandboxHealth(false, "The engine does not answer.") };
        await using var host = await HostAsync(s => s.AddSingleton<ISandboxProvider>(sandbox)
            .AddSingleton<IComponentHealthCheck>(new StubCheck("prism-agents-knowledge", required: false, HealthCheckResult.Unhealthy("Prism-RAG does not answer."))));
        var health = host.Services.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(Ct);
        var ready = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);

        report.Status.Should().Be(HealthStatus.Degraded);
        report.Entries["prism-agents-sandbox"].Status.Should().Be(HealthStatus.Degraded);
        report.Entries["prism-agents-sandbox"].Description.Should().Contain("fake").And.Contain("code tools are unavailable");
        report.Entries["prism-agents-knowledge"].Status.Should().Be(HealthStatus.Degraded, "an optional check is never worse than degraded");
        report.Entries["prism-agents-knowledge"].Tags.Should().Equal(PrismAgentsHealthTags.Optional);
        ready.Status.Should().Be(HealthStatus.Healthy, "readiness reflects the required dependencies only");
    }

    [Fact]
    public async Task A_slow_dependency_times_out()
    {
        await using var host = await HostAsync(s => s.AddSingleton<IComponentHealthCheck>(new SlowCheck()), timeout: TimeSpan.FromMilliseconds(200));
        var health = host.Services.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(r => r.Name == "prism-agents-slow", Ct);

        var entry = report.Entries["prism-agents-slow"];
        entry.Status.Should().Be(HealthStatus.Unhealthy);
        entry.Description.Should().Contain("time limit");
        entry.Duration.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task No_description_holds_a_secret()
    {
        await using var host = await HostAsync(s => s.AddSingleton<IComponentHealthCheck>(new ThrowingCheck()));
        var health = host.Services.GetRequiredService<HealthCheckService>();

        var report = await health.CheckHealthAsync(Ct);

        var entry = report.Entries["prism-agents-throwing"];
        entry.Status.Should().Be(HealthStatus.Unhealthy);
        entry.Description.Should().NotContain("hunter2").And.NotContain("Password").And.Contain("InvalidOperationException");
        entry.Exception.Should().BeNull("an exception's message can hold a connection string");
        entry.Data.Should().BeEmpty();
        report.Entries.Values.Should().OnlyContain(e => e.Description != null && !e.Description.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_tenant_deletion_past_its_deadline_makes_readiness_degraded_and_never_unready()
    {
        await using var host = await HostAsync();
        var health = host.Services.GetRequiredService<HealthCheckService>();
        var check = host.Services.GetServices<IComponentHealthCheck>().OfType<TenantDeletionsHealthCheck>().Single();

        var before = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);
        check.Record(overdue: 2, host.Time.GetUtcNow());
        var overdue = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);
        check.Record(overdue: 0, host.Time.GetUtcNow());
        var after = await health.CheckHealthAsync(r => r.Tags.Contains(PrismAgentsHealthTags.Ready), Ct);

        before.Entries["prism-agents-tenant-deletions"].Description.Should().Contain("No retention pass");
        overdue.Status.Should().Be(HealthStatus.Degraded, "an overdue deletion degrades the instance and does not take it out of rotation");
        overdue.Entries["prism-agents-tenant-deletions"].Description.Should().Contain("2 tenant deletion(s) were past their deadline");
        after.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task A_retention_pass_records_the_overdue_deletions_it_found()
    {
        await using var host = await HostAsync();
        var check = host.Services.GetServices<IComponentHealthCheck>().OfType<TenantDeletionsHealthCheck>().Single();

        var result = await Prism.Agents.Lifecycle.RetentionService.Create(host.Services).RunOnceAsync(Ct);

        result.Ran.Should().BeTrue();
        (await check.CheckHealthAsync(new HealthCheckContext(), Ct)).Description.Should().Contain("No tenant deletion was past its deadline");
    }

    private static Task<AgentTestHost> HostAsync(Action<IServiceCollection>? services = null, TimeSpan? timeout = null) =>
        AgentTestHost.Create()
            .WithServices(s =>
            {
                services?.Invoke(s);
                s.AddLogging().AddHealthChecks().AddPrismAgentsHealthChecks(timeout);
            })
            .BuildAsync(Ct);

    private sealed class StubCheck(string name, bool required, HealthCheckResult result) : IComponentHealthCheck
    {
        public string Name => name;

        public bool Required => required;

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }

    private sealed class SlowCheck : IComponentHealthCheck
    {
        public string Name => "prism-agents-slow";

        public bool Required => true;

        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return HealthCheckResult.Healthy();
        }
    }

    private sealed class ThrowingCheck : IComponentHealthCheck
    {
        public string Name => "prism-agents-throwing";

        public bool Required => true;

        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Could not connect: Host=db;Username=app;Password=hunter2");
    }
}

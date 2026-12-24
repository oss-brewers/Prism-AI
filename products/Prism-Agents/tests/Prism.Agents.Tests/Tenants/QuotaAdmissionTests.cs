using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Configuration;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Storage;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.Steppers;
using GatewayQuota = Prism.Gateway.QuotaKind;
using QuotaKind = Prism.Agents.Storage.QuotaKind;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.4: admission under the quotas (design 09, section 3; TEN-6, GWY-6), in memory: the tenant's limit, else the deployment's default;
/// the warning at the configured share of a limit; a tenant already over a quota of Prism Gateway's refused before a run exists; and the
/// settings of <c>Prism:Agents:Quotas</c>. PostgreSQL's counter under contention is <c>TenantQuotaTests</c> of the integration tier. The warning's
/// counter belongs to the process's meter, which every rig shares, so the class runs alone.</summary>
[Trait("Category", "Component")]
[Collection(ProcessMeters.Name)]
public sealed class QuotaAdmissionTests
{
    [Fact]
    public async Task The_tenants_own_limit_replaces_the_deployments_default()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => (o.Quotas.DefaultConcurrentRuns, o.Quotas.MaxConcurrentRuns) = (1, 3)));
        await rig.Host.Runner.StartAsync(Request(), Ct);
        var second = async () => await rig.Host.Runner.StartAsync(Request(), Ct);
        (await second.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.QuotaExceeded);

        await rig.Host.Services.GetRequiredService<ITenantStore>().WriteQuotaAsync(rig.Host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 3), Ct);

        await rig.Host.Runner.StartAsync(Request(), Ct);
    }

    [Fact]
    public async Task An_admission_that_reaches_the_warning_share_warns_once_on_the_way_up()
    {
        var warnings = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == ConcurrentRunQuota.MeterName && instrument.Name == "prism.agents.quota.warnings")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            if (tags.ToArray().Any(t => t.Key == "quota" && Equals(t.Value, "concurrent_runs")))
            {
                Interlocked.Add(ref warnings, value);
            }
        });
        listener.Start();
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithOptions(o => o.Quotas.DefaultConcurrentRuns = 5));
        var before = Interlocked.Read(ref warnings);

        for (var i = 0; i < 5; i++)
        {
            await rig.Host.Runner.StartAsync(Request(), Ct);
        }

        (Interlocked.Read(ref warnings) - before).Should().Be(1, "the fourth start reached 80% of five, and the fifth was past it");
    }

    [Fact]
    public async Task A_tenant_already_over_a_gateway_quota_is_refused_before_a_run_exists()
    {
        var store = Substitute.For<IQuotaStore>();
        var now = new DateTimeOffset(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
        store.GetUsageAsync("default", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(new QuotaSnapshot(new TenantQuotas { TokensPerDay = 1_000 },
            [new QuotaCounter(GatewayQuota.TokensPerDay, DateOnly.FromDateTime(now.UtcDateTime), 1_000, null)], now));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.StartingAt(now).WithServices(s => s.AddSingleton(store)));

        var start = async () => await rig.Host.Runner.StartAsync(Request(), Ct);

        var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
        (error.Code, error.RetryAfter, error.Metadata!["quota"]).Should().Be((AgentErrorCodes.QuotaExceeded, TimeSpan.FromHours(9), (object)"tokens_per_day"));
        (await rig.Runs.ListAsync(rig.Host.Tenant, new RunQuery(), Ct)).Items.Should().BeEmpty("nothing was created");
        rig.ModelCalls.Should().Be(0);
    }

    [Fact]
    public async Task A_monthly_gateway_quota_is_retried_at_the_start_of_the_next_month_and_one_with_room_admits()
    {
        var store = Substitute.For<IQuotaStore>();
        var now = new DateTimeOffset(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);
        store.GetUsageAsync("default", Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(
            new QuotaSnapshot(new TenantQuotas { CostPerMonth = 10m, TokensPerDay = 5_000 },
                [new QuotaCounter(GatewayQuota.CostPerMonth, new DateOnly(2026, 12, 1), 10.5m, null), new QuotaCounter(GatewayQuota.TokensPerDay, new DateOnly(2026, 12, 23), 10, null)], now),
            new QuotaSnapshot(new TenantQuotas { CostPerMonth = 10m }, [new QuotaCounter(GatewayQuota.CostPerMonth, new DateOnly(2026, 12, 1), 9m, null)], now));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.StartingAt(now).WithServices(s => s.AddSingleton(store)));

        var refused = async () => await rig.Host.Runner.StartAsync(Request(), Ct);
        var error = (await refused.Should().ThrowAsync<RunRefusedException>()).Which.Error;

        (error.Metadata!["quota"], error.RetryAfter).Should().Be(((object)"cost_per_month", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero) - now));
        await rig.Host.Runner.StartAsync(Request(), Ct);
    }

    [Fact]
    public async Task A_gateway_quota_store_that_cannot_be_read_leaves_the_decision_to_the_gateway()
    {
        var store = Substitute.For<IQuotaStore>();
        store.GetUsageAsync(default!, default, default).ReturnsForAnyArgs<ValueTask<QuotaSnapshot>>(_ => throw new TimeoutException("slow"));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton(store)));

        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        handle.Id.Value.Should().NotBeEmpty();
    }

    [Fact]
    public void The_quota_settings_are_validated()
    {
        var errors = QuotasOptionsValidator.Collect(new QuotasOptions { DefaultConcurrentRuns = -1, WarningFraction = 0 }, QuotasOptionsValidator.Section).ToList();

        errors.Select(e => e.Setting).Should().Equal("Prism:Agents:Quotas:DefaultConcurrentRuns", "Prism:Agents:Quotas:WarningFraction");
        QuotasOptionsValidator.Collect(new QuotasOptions { DefaultConcurrentRuns = 0, WarningFraction = 1 }, QuotasOptionsValidator.Section).Should().BeEmpty();
        QuotasOptionsValidator.Collect(null, QuotasOptionsValidator.Section).Should().ContainSingle();
        QuotasOptionsValidator.Collect(new QuotasOptions { MaxConcurrentRuns = -1 }, QuotasOptionsValidator.Section).Select(e => e.Setting)
            .Should().Equal("Prism:Agents:Quotas:MaxConcurrentRuns");
        QuotasOptionsValidator.Collect(new QuotasOptions { DefaultConcurrentRuns = 5, MaxConcurrentRuns = 4 }, QuotasOptionsValidator.Section).Should().ContainSingle()
            .Which.Message.Should().Contain("above the ceiling");
        QuotasOptionsValidator.Collect(new QuotasOptions { DefaultConcurrentRuns = 4, MaxConcurrentRuns = 4 }, QuotasOptionsValidator.Section).Should().BeEmpty();
        PrismAgentsOptionsValidator.Collect(new PrismAgentsOptions { Quotas = new QuotasOptions { WarningFraction = 1.5 } })
            .Should().Contain(e => e.Setting == "Prism:Agents:Quotas:WarningFraction");
    }
}

/// <summary>The tests that count what the process's meters record: no other test runs beside them, since every rig of the process adds to the same
/// instruments.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessMeters
{
    public const string Name = "Process meters";
}

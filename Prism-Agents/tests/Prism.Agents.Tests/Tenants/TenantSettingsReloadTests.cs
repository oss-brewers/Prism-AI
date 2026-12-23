using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.3: a changed setting applies to the next run with no restart, a run in flight keeps the settings it started with, and a store
/// that cannot be read refuses the run (design 09, sections 2 and 10; TEN-13).</summary>
[Trait("Category", "Component")]
public sealed class TenantSettingsReloadTests
{
    [Fact]
    public async Task A_changed_setting_applies_to_the_next_run_and_a_run_in_flight_keeps_its_version()
    {
        await using var host = await MultiTenantAsync();
        var ceiling = RunLimits.FromOptions(new LimitsOptions().Ceiling);
        await TenantSettingsTests.WriteAsync(host, "acme", new TenantSettings { LimitCeiling = ceiling with { MaxSteps = 10 } });
        var first = await host.Runner.StartAsync(Request("acme") with { Limits = RunLimits.Default with { MaxSteps = 8 } }, Ct);

        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        await admin.UpdateSettingsAsync(new(), new TenantId("acme"), new TenantSettings { LimitCeiling = ceiling with { MaxSteps = 5 } }, 1, Ct);
        var next = () => host.Runner.StartAsync(Request("acme") with { Limits = RunLimits.Default with { MaxSteps = 8 } }, Ct).AsTask();
        (await next.Should().ThrowAsync<RunRefusedException>("the change applies at once, with no restart")).Which.Error.Code.Should().Be(AgentErrorCodes.LimitsAboveCeiling);
        var second = await host.Runner.StartAsync(Request("acme"), Ct);

        var runs = host.Services.GetRequiredService<IRunStore>();
        var inFlight = (await runs.GetAsync(first.Tenant, first.Id, Ct))!;
        (inFlight.SettingsVersion, (await runs.GetAsync(second.Tenant, second.Id, Ct))!.SettingsVersion).Should().Be((1, 2));
        var settings = PolicyServices.Of(host.Services).Settings;
        (await settings.GetAsync(inFlight.Tenant, inFlight.SettingsVersion, Ct)).Settings.LimitCeiling!.MaxSteps.Should().Be(10, "a run in flight reads the version it started under");
        (await settings.GetAsync(inFlight.Tenant, null, Ct)).Settings.LimitCeiling!.MaxSteps.Should().Be(5);
    }

    [Fact]
    public async Task One_version_is_read_from_the_store_once_within_the_expiry_and_the_tenants_status_every_time()
    {
        await using var host = await MultiTenantAsync(b => b.WithOptions(o => o.Tenancy.SettingsCacheExpiry = TimeSpan.FromSeconds(30)));
        await TenantSettingsTests.WriteAsync(host, "acme", new TenantSettings { CaptureContent = false });
        var counting = new CountingTenantStore(host.Services.GetRequiredService<ITenantStore>());
        var provider = new TenantSettingsProvider(counting, host.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<PrismAgentsOptions>>(), host.Time);
        var acme = new TenantId("acme");
        await provider.GetAsync(acme, null, Ct);
        await provider.GetAsync(acme, null, Ct);
        (counting.Records, counting.Settings).Should().Be((2, 1));
        host.Time.Advance(TimeSpan.FromSeconds(31));
        await provider.GetAsync(acme, null, Ct);
        counting.Settings.Should().Be(2, "the entry expired");
        await host.Services.GetRequiredService<ITenantStore>().SetStatusAsync(acme, TenantStatus.Suspended, Ct);
        (await provider.GetAsync(acme, null, Ct)).Record!.Status.Should().Be(TenantStatus.Suspended, "the status is never cached");
        var none = await provider.GetAsync(new TenantId("nobody"), null, Ct);
        (none.Record, none.Version).Should().Be((null, 0));
        var gone = () => provider.GetAsync(acme, 9, Ct).AsTask();
        (await gone.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.TenantUnavailable);
    }

    [Fact]
    public async Task A_store_that_cannot_be_read_refuses_the_run_and_says_a_retry_can_succeed()
    {
        var failing = Substitute.For<ITenantStore>();
        failing.GetAsync(default, default).ReturnsForAnyArgs<ValueTask<TenantRecord?>>(_ => throw new TimeoutException("the database did not answer"));
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(failing)));
        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();
        var error = (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error;
        (error.Code, error.Retryable).Should().Be((AgentErrorCodes.TenantUnavailable, true));
    }

    private sealed class CountingTenantStore(ITenantStore inner) : ITenantStore
    {
        public int Records { get; private set; }

        public int Settings { get; private set; }

        public StoreDescriptor Descriptor => inner.Descriptor;

        public ValueTask<TenantRecord?> GetAsync(TenantId tenant, CancellationToken ct)
        {
            Records++;
            return inner.GetAsync(tenant, ct);
        }

        public ValueTask<TenantRecord> CreateAsync(TenantId tenant, NewTenant values, CancellationToken ct) => inner.CreateAsync(tenant, values, ct);

        public ValueTask<TenantSettingsVersion> WriteSettingsAsync(TenantId tenant, TenantSettings settings, int expectedVersion, string changedBy, CancellationToken ct) =>
            inner.WriteSettingsAsync(tenant, settings, expectedVersion, changedBy, ct);

        public ValueTask<TenantSettingsVersion?> ReadSettingsAsync(TenantId tenant, int? version, CancellationToken ct)
        {
            Settings++;
            return inner.ReadSettingsAsync(tenant, version, ct);
        }

        public ValueTask SetStatusAsync(TenantId tenant, TenantStatus status, CancellationToken ct) => inner.SetStatusAsync(tenant, status, ct);

        public ValueTask WriteQuotaAsync(TenantId tenant, QuotaLimit limit, CancellationToken ct) => inner.WriteQuotaAsync(tenant, limit, ct);

        public ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(TenantId tenant, CancellationToken ct) => inner.ReadQuotasAsync(tenant, ct);
    }
}

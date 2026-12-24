using AwesomeAssertions;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="ITenantStore"/> (design 03, section 6): a tenant is created once, its settings are versioned and a
/// stale write is refused, old versions stay readable, and quotas are the tenant's own.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class TenantStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A tenant is created active, once, and read back; another tenant's read finds nothing.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_tenant_is_created_once_and_read_back()
    {
        var stores = await StoresAsync();
        var created = await stores.Tenants.CreateAsync(Tenants.First, new NewTenant { DisplayName = "First", CreatedAt = Next() }, Ct);
        var again = await stores.Tenants.CreateAsync(Tenants.First, new NewTenant { DisplayName = "Other", CreatedAt = Next() }, Ct);
        again.Should().BeEquivalentTo(created);
        (created.Id, created.Status, created.DisplayName, created.SettingsVersion).Should().Be((Tenants.First, TenantStatus.Active, "First", 0));
        (await stores.Tenants.GetAsync(Tenants.First, Ct)).Should().BeEquivalentTo(created);
        (await stores.Tenants.GetAsync(Tenants.Second, Ct)).Should().BeNull();
    }

    /// <summary>Settings are versioned, a stale write is refused with <c>settings.version_conflict</c>, and old versions stay readable.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Settings_are_versioned_and_a_stale_write_is_refused()
    {
        var stores = await StoresAsync();
        await stores.Tenants.CreateAsync(Tenants.First, new NewTenant { CreatedAt = Next() }, Ct);
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, null, Ct)).Should().BeNull("no settings were written");
        var narrow = new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 10 } };
        var v1 = await stores.Tenants.WriteSettingsAsync(Tenants.First, narrow, 0, "operator", Ct);
        (v1.Version, v1.ChangedBy, v1.Tenant).Should().Be((1, "operator", Tenants.First));
        var stale = () => stores.Tenants.WriteSettingsAsync(Tenants.First, new TenantSettings(), 0, "operator", Ct).AsTask();
        (await stale.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsVersionConflict);
        var v2 = await stores.Tenants.WriteSettingsAsync(Tenants.First, new TenantSettings(), 1, "operator", Ct);
        v2.Version.Should().Be(2);
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, null, Ct))!.Version.Should().Be(2);
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, 1, Ct))!.Settings.Should().Be(narrow);
        (await stores.Tenants.GetAsync(Tenants.First, Ct))!.SettingsVersion.Should().Be(2);
        (await stores.Tenants.ReadSettingsAsync(Tenants.Second, 1, Ct)).Should().BeNull();
    }

    /// <summary>Every member of the settings survives the store: the limits, the tool policy, content capture and the sandbox policy with its
    /// level, limits and destinations (design 09, section 2). A store that serialises the settings is held to every member that WP-3.3 added.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Every_member_of_the_settings_survives_the_store()
    {
        var stores = await StoresAsync();
        await stores.Tenants.CreateAsync(Tenants.First, new NewTenant { CreatedAt = Next() }, Ct);
        var settings = new TenantSettings
        {
            LimitCeiling = RunLimits.Default with { MaxSteps = 12, MaxCost = 2.5m, MaxActiveTime = TimeSpan.FromMinutes(3) },
            Tools = new ToolPolicy { Allowed = ["find_order", "refund_order"], MaxRisk = Prism.Agents.Tools.ToolRisk.StateChanging },
            CaptureContent = true,
            Sandbox = new Agents.Sandbox.SandboxPolicy
            {
                MinimumIsolation = Agents.Sandbox.SandboxIsolation.VirtualMachine,
                Limits = Agents.Sandbox.SandboxLimits.Default with { MemoryBytes = 128L * 1024 * 1024, WallClock = TimeSpan.FromSeconds(20), Processors = 0.5 },
                NetworkDestinations = [new Agents.Sandbox.SandboxDestination("pypi.org", 443)],
            },
        };
        await stores.Tenants.WriteSettingsAsync(Tenants.First, settings, 0, "operator", Ct);
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, null, Ct))!.Settings.Should().Be(settings);
        var defaults = await stores.Tenants.WriteSettingsAsync(Tenants.First, new TenantSettings(), 1, "operator", Ct);
        (await stores.Tenants.ReadSettingsAsync(Tenants.First, defaults.Version, Ct))!.Settings.Should().Be(new TenantSettings(), "unset members stay unset");
    }

    /// <summary>A tenant's status is set and read.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_tenants_status_is_set()
    {
        var stores = await StoresAsync();
        await stores.Tenants.CreateAsync(Tenants.First, new NewTenant { CreatedAt = Next() }, Ct);
        await stores.Tenants.CreateAsync(Tenants.Second, new NewTenant { CreatedAt = Next() }, Ct);
        await stores.Tenants.SetStatusAsync(Tenants.First, TenantStatus.Suspended, Ct);
        var first = await stores.Tenants.GetAsync(Tenants.First, Ct);
        (first!.Status, first.SuspendedAt.HasValue).Should().Be((TenantStatus.Suspended, true));
        (await stores.Tenants.GetAsync(Tenants.Second, Ct))!.Status.Should().Be(TenantStatus.Active);
    }

    /// <summary>A tenant's quota is written, replaced and read, and is the tenant's own.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Quotas_are_the_tenants_own()
    {
        var stores = await StoresAsync();
        await stores.Tenants.WriteQuotaAsync(Tenants.First, new QuotaLimit(QuotaKind.ConcurrentRuns, 5), Ct);
        await stores.Tenants.WriteQuotaAsync(Tenants.First, new QuotaLimit(QuotaKind.ConcurrentRuns, 3), Ct);
        (await stores.Tenants.ReadQuotasAsync(Tenants.First, Ct)).Should().Equal(new QuotaLimit(QuotaKind.ConcurrentRuns, 3));
        (await stores.Tenants.ReadQuotasAsync(Tenants.Second, Ct)).Should().BeEmpty();
    }
}

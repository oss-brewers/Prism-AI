using System.Security.Claims;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.RunHosts;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.3: a tenant's settings are read and written through <see cref="ITenantAdministration"/>, each write records who and when and
/// is audited by the names of the fields it changed, a write that would widen the deployment is refused, and each setting takes effect in the
/// component that reads it, which names the tenant (design 09, sections 2 and 5; TEN-5).</summary>
[Trait("Category", "Component")]
public sealed class TenantSettingsTests
{
    private static readonly ClaimsPrincipal Operator = new(new ClaimsIdentity([new Claim("sub", "ops-ana")], "test"));

    [Fact]
    public async Task Settings_are_written_and_read_back_and_a_write_records_who_and_when()
    {
        await using var host = await MultiTenantAsync();
        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        var acme = new TenantId("acme");
        var created = await admin.CreateAsync(Operator, acme, new NewTenant { DisplayName = "Acme", CreatedAt = host.Time.GetUtcNow() }, Ct);
        (created.Status, created.SettingsVersion).Should().Be((TenantStatus.Active, 0));
        (await admin.CreateAsync(Operator, acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct)).Should().Be(created, "a tenant is created once");
        var settings = new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 12 }, Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging } };
        host.Time.Advance(TimeSpan.FromMinutes(5));
        var written = await admin.UpdateSettingsAsync(Operator, acme, settings, expectedVersion: 0, Ct);
        (written.Version, written.ChangedBy, written.ChangedAt).Should().Be((1, "ops-ana", host.Time.GetUtcNow()));
        (await admin.ReadSettingsAsync(Operator, acme, null, Ct))!.Settings.Should().Be(settings);
        (await admin.ReadSettingsAsync(Operator, new TenantId("globex"), null, Ct)).Should().BeNull("another tenant's settings are its own");
        var stale = () => admin.UpdateSettingsAsync(Operator, acme, new TenantSettings(), expectedVersion: 0, Ct).AsTask();
        (await stale.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsVersionConflict);
        var missing = () => admin.UpdateSettingsAsync(Operator, new TenantId("nobody"), settings, 0, Ct).AsTask();
        await missing.Should().ThrowAsync<AgentException>();
    }

    [Fact]
    public async Task A_change_is_audited_with_the_names_of_the_fields_and_never_their_values()
    {
        await using var host = await MultiTenantAsync();
        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        var acme = new TenantId("acme");
        await admin.CreateAsync(Operator, acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await admin.UpdateSettingsAsync(Operator, acme, new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 7 } }, 0, Ct);
        await admin.UpdateSettingsAsync(Operator, acme, new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 7 }, Tools = new ToolPolicy { Allowed = ["find_order"] } }, 1, Ct);
        var records = await host.Services.GetRequiredService<IAuditStore>().ReadAsync(acme, AuditRange.All, Ct).ToListAsync(Ct);
        records.Select(r => r.Action).Should().Equal("tenant.create", "settings.change", "settings.change");
        records.Should().OnlyContain(r => r.ActorId == "ops-ana" && r.TargetId == "acme");
        records[1].Details["fields"].Should().Be("LimitCeiling");
        records[2].Details["fields"].Should().Be("Tools");
        records[2].Details["version"].Should().Be("2");
        string.Join(' ', records.SelectMany(r => r.Details.Values)).Should().NotContain("find_order").And.NotContain("7", "values are not audited");
    }

    [Fact]
    public async Task A_write_that_would_widen_the_deployment_is_refused_naming_every_field_and_writes_nothing()
    {
        await using var host = await MultiTenantAsync(b => b.WithOptions(o => { o.Tools.MaxRisk = ToolRisk.StateChanging; o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel; }));
        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        var acme = new TenantId("acme");
        await admin.CreateAsync(Operator, acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        var wider = new TenantSettings
        {
            LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxSteps = 1_000 },
            Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging },
            Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.SharedKernel, NetworkDestinations = [new SandboxDestination("pypi.org", 443)] },
        };
        var write = () => admin.UpdateSettingsAsync(Operator, acme, wider, 0, Ct).AsTask();
        var error = (await write.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);
        error.Kind.Should().Be(ErrorKind.Validation);
        ((string[])error.Metadata!["fields"]!).Should().BeEquivalentTo("LimitCeiling:MaxSteps", "Sandbox:MinimumIsolation", "Sandbox:NetworkDestinations:pypi.org:443");
        error.Message.Should().Contain("Prism:Agents:Limits:Ceiling");
        (await admin.ReadSettingsAsync(Operator, acme, null, Ct)).Should().BeNull("nothing was written");
        var reserved = () => admin.UpdateSettingsAsync(Operator, TenantId.System, new TenantSettings(), 0, Ct).AsTask();
        await reserved.Should().ThrowAsync<ArgumentException>("the system chain's tenant is not administered");
    }

    [Fact]
    public async Task The_tenants_limit_ceiling_takes_effect_in_admission()
    {
        await using var host = await MultiTenantAsync();
        await WriteAsync(host, "acme", new TenantSettings { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxSteps = 5 } });
        var start = () => host.Runner.StartAsync(Request("acme") with { Limits = RunLimits.Default with { MaxSteps = 6 } }, Ct).AsTask();
        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.LimitsAboveCeiling);
        var handle = await host.Runner.StartAsync(Request("globex") with { Limits = RunLimits.Default with { MaxSteps = 6 } }, Ct);
        handle.Tenant.Value.Should().Be("globex", "another tenant has the deployment's ceiling");
    }

    [Fact]
    public async Task The_tool_policies_of_the_tenant_and_the_deployment_take_effect_in_admission()
    {
        await using var host = await MultiTenantAsync();
        await WriteAsync(host, "acme", new TenantSettings { Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging } });
        var start = () => host.Runner.StartAsync(Request("acme"), Ct).AsTask();
        (await start.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.PolicyNotPermitted);

        await using var strict = await MultiTenantAsync(b => b.WithOptions(o => o.Tools.Allowed = ["find_order"]));
        var refused = () => strict.Runner.StartAsync(Request("globex"), Ct).AsTask();
        (await refused.Should().ThrowAsync<RunRefusedException>("the deployment's allow-list applies to a tenant with no settings")).Which.Error.Message.Should().Contain("refund_order");
    }

    [Fact]
    public async Task The_tenants_sandbox_minimum_takes_effect_where_a_sandbox_is_acquired()
    {
        var provider = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel);
        await using var host = await MultiTenantAsync(b => b.WithServices(s => s.AddSingleton<ISandboxProvider>(provider)));
        await WriteAsync(host, "acme", new TenantSettings { Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine } });
        var sandbox = PolicyServices.Of(host.Services).Sandbox;
        var acquire = () => sandbox.AcquireAsync(new SandboxAcquireRequest(new TenantId("acme"), SessionId.New(host.Time), FakeSandboxProvider.Language), Ct).AsTask();
        var error = (await acquire.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Metadata!["required"], error.Metadata["available"]).Should().Be((AgentErrorCodes.SandboxIsolationTooLow, "VirtualMachine", "UserSpaceKernel"));
        await using var globex = (await sandbox.AcquireAsync(new SandboxAcquireRequest(new TenantId("globex"), SessionId.New(host.Time), FakeSandboxProvider.Language), Ct)).Sandbox;
        globex.Isolation.Should().Be(SandboxIsolation.UserSpaceKernel);
    }

    [Fact]
    public async Task Content_capture_is_on_for_a_tenant_only_when_the_deployment_allows_it()
    {
        await using var host = await MultiTenantAsync();
        await WriteAsync(host, "acme", new TenantSettings { CaptureContent = false });
        var settings = PolicyServices.Of(host.Services).Settings;
        (await settings.GetAsync(new TenantId("acme"), null, Ct)).Settings.CaptureContent.Should().BeFalse();
        var refused = () => WriteAsync(host, "acme", new TenantSettings { CaptureContent = true }, expected: 1);
        (await refused.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);

        await using var capturing = await MultiTenantAsync(b => b.WithOptions(o => o.Telemetry.CaptureContent = true));
        await WriteAsync(capturing, "acme", new TenantSettings { CaptureContent = true });
        (await PolicyServices.Of(capturing.Services).Settings.GetAsync(new TenantId("acme"), null, Ct)).Settings.CaptureContent.Should().BeTrue();
        (await PolicyServices.Of(capturing.Services).Settings.GetAsync(new TenantId("globex"), null, Ct)).Settings.CaptureContent.Should().BeFalse("a tenant's own switch is off by default");
    }

    internal static async Task WriteAsync(AgentTestHost host, string tenant, TenantSettings settings, int expected = 0)
    {
        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        await admin.CreateAsync(Operator, new TenantId(tenant), new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await admin.UpdateSettingsAsync(Operator, new TenantId(tenant), settings, expected, Ct);
    }
}

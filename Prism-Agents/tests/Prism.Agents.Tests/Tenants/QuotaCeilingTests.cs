using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.Steppers;
using QuotaKind = Prism.Agents.Storage.QuotaKind;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-9.4, R-3 (the owner's decision of 2026-12-24): a tenant's quota on concurrent runs is held to the deployment's ceiling,
/// <c>Prism:Agents:Quotas:MaxConcurrentRuns</c>, else <c>DefaultConcurrentRuns</c> (the narrowing rule of design 09, section 2). A tenant
/// administrator, who holds <c>settings.write</c>, changes the limit within the ceiling; a request above it is refused with
/// <c>settings.exceeds_deployment</c>, writes nothing and is audited as denied; and a limit stored above the ceiling is applied as the ceiling.
/// PostgreSQL's half is <c>TenantQuotaTests</c> of the integration tier.</summary>
[Trait("Category", "Component")]
[Trait("Category", "Security")]
public sealed class QuotaCeilingTests
{
    private static readonly ClaimsPrincipal TenantAdmin = new(new ClaimsIdentity([new Claim("sub", "admin-ana")], "test"));

    // The tenant administrator's grants: settings.read and settings.write in the tenant, and nothing of the operator's (tenants.manage).
    private static readonly IPermissionAuthorizer TenantAdministrator = new SettingsOnly();

    [Fact]
    public async Task A_tenant_administrator_changes_the_limit_within_the_ceiling_and_a_request_above_it_is_refused_and_audited()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => Admin(h).WithOptions(o => (o.Quotas.DefaultConcurrentRuns, o.Quotas.MaxConcurrentRuns) = (2, 4)));
        var admin = rig.Host.Services.GetRequiredService<ITenantAdministration>();
        var tenant = rig.Host.Tenant;

        await admin.UpdateQuotasAsync(TenantAdmin, tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 4)], Ct);
        var above = () => admin.UpdateQuotasAsync(TenantAdmin, tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 1_000)], Ct).AsTask();

        var error = (await above.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Metadata!["limit"], error.Metadata["ceiling"]).Should().Be((AgentErrorCodes.SettingsExceedsDeployment, (object)1_000L, (object)4L));
        error.Message.Should().Contain("Prism:Agents:Quotas:MaxConcurrentRuns");
        (await admin.ReadQuotasAsync(TenantAdmin, tenant, Ct)).Should().Equal([new QuotaLimit(QuotaKind.ConcurrentRuns, 4)], "the refused request wrote nothing");
        var records = await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(tenant, AuditRange.All, Ct).Where(r => r.Action == AuditActions.QuotaChange).ToListAsync(Ct);
        records.Select(r => r.Outcome).Should().Equal(AuditOutcomes.Succeeded, AuditOutcomes.Denied);
        (records[1].ActorId, records[1].Details["requested"], records[1].Details["ceiling"], records[1].Details["code"])
            .Should().Be(("admin-ana", "1000", "4", AgentErrorCodes.SettingsExceedsDeployment));
    }

    [Fact]
    public async Task Without_a_ceiling_of_its_own_the_deployments_default_is_the_ceiling_so_a_tenant_can_lower_it_and_not_raise_it()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => Admin(h).WithOptions(o => o.Quotas.DefaultConcurrentRuns = 3));
        var admin = rig.Host.Services.GetRequiredService<ITenantAdministration>();

        await admin.UpdateQuotasAsync(TenantAdmin, rig.Host.Tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 1)], Ct);
        var raise = () => admin.UpdateQuotasAsync(TenantAdmin, rig.Host.Tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 4)], Ct).AsTask();

        (await raise.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);
        await rig.Host.Runner.StartAsync(Request(), Ct);
        var second = async () => await rig.Host.Runner.StartAsync(Request(), Ct);
        (await second.Should().ThrowAsync<RunRefusedException>()).Which.Error.Metadata!["limit"].Should().Be(1L, "the lowered limit applies");
    }

    [Fact]
    public async Task A_limit_stored_above_the_ceiling_is_applied_as_the_ceiling()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => Admin(h).WithOptions(o => o.Quotas.MaxConcurrentRuns = 2));

        // Written before the ceiling was lowered, or by a path that bypasses the administration: the admission still narrows it on read.
        await rig.Host.Services.GetRequiredService<ITenantStore>().WriteQuotaAsync(rig.Host.Tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 50), Ct);
        await rig.Host.Runner.StartAsync(Request(), Ct);
        await rig.Host.Runner.StartAsync(Request(), Ct);
        var third = async () => await rig.Host.Runner.StartAsync(Request(), Ct);

        (await third.Should().ThrowAsync<RunRefusedException>()).Which.Error.Metadata!["limit"].Should().Be(2L);
    }

    [Fact]
    public async Task With_neither_a_default_nor_a_ceiling_any_limit_is_accepted()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => Admin(h));
        var admin = rig.Host.Services.GetRequiredService<ITenantAdministration>();

        await admin.UpdateQuotasAsync(TenantAdmin, rig.Host.Tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 1_000)], Ct);

        (await admin.ReadQuotasAsync(TenantAdmin, rig.Host.Tenant, Ct)).Should().ContainSingle().Which.Limit.Should().Be(1_000);
    }

    private static AgentTestHost.Builder Admin(AgentTestHost.Builder host) => host.WithServices(s => s.AddSingleton(TenantAdministrator));

    private sealed class SettingsOnly : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(permission is Permissions.SettingsRead or Permissions.SettingsWrite);
    }
}

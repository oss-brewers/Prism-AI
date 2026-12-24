using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Management;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Tenants;

namespace Prism.Agents.Tests.Authorization;

/// <summary>WP-3.6, <c>ManagementScopeTests</c> (design 09, sections 4 to 6; TEN-14; adds to WP-0.4's rule): a read across tenants needs
/// <c>runs.read_all_tenants</c> in the system scope, which no grant within a tenant reaches; each use is audited in the system chain before anything
/// is read; a background service's scope is audited once per process; and nothing on the run path leads to a scope or to the reader.</summary>
[Trait("Category", "Component")]
public sealed class ManagementScopeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_read_across_tenants_needs_the_permission_in_the_system_scope_and_strips_content()
    {
        await using var rig = await LifecycleRig.CreateAsync(authorizer: new ClaimsAuthorizer());
        var acme = await rig.TenantAsync("acme");
        var globex = await rig.TenantAsync("globex");
        await rig.RunAsync(acme, "acme order");
        await rig.RunAsync(globex, "globex order");
        var reader = rig.Host.Services.GetRequiredService<IRunReader>();

        var withinTenant = async () => await reader.ListAcrossTenantsAsync(Callers.Of("acme", Permissions.RunsReadAllTenants), new ManagementRunQuery(), Ct);
        await withinTenant.Should().ThrowAsync<PermissionDeniedException>("a grant within a tenant does not reach across tenants");
        var tenants = async () => await rig.Admin.ListTenantsAsync(Callers.Of("acme", Permissions.TenantsManage, Permissions.RunsReadAllTenants), new TenantQuery(), Ct);
        await tenants.Should().ThrowAsync<PermissionDeniedException>();

        var system = Callers.Of(TenantId.System.Value, Permissions.RunsReadAllTenants);
        var page = await reader.ListAcrossTenantsAsync(system, new ManagementRunQuery(), Ct);
        var listed = await rig.Admin.ListTenantsAsync(system, new TenantQuery(), Ct);

        page.Items.Select(r => r.Tenant).Should().BeEquivalentTo([acme, globex]);
        page.Items.Should().OnlyContain(r => r.Output == null, "content is never in a page across tenants");
        listed.Items.Select(t => t.Id).Should().Contain([acme, globex]);
        (await reader.ListAcrossTenantsAsync(system, new ManagementRunQuery { Tenant = acme }, Ct)).Items.Should().ContainSingle();
    }

    [Fact]
    public async Task Each_use_is_audited_in_the_system_chain_and_a_refusal_too()
    {
        await using var rig = await LifecycleRig.CreateAsync(authorizer: new ClaimsAuthorizer());
        var reader = rig.Host.Services.GetRequiredService<IRunReader>();
        var system = Callers.Of(TenantId.System.Value, Permissions.RunsReadAllTenants);

        await reader.ListAcrossTenantsAsync(system, new ManagementRunQuery { Status = Runs.RunStatus.Running }, Ct);
        await rig.Admin.ListTenantsAsync(system, new TenantQuery(), Ct);
        var refused = async () => await reader.ListAcrossTenantsAsync(Callers.Of(TenantId.System.Value), new ManagementRunQuery(), Ct);
        await refused.Should().ThrowAsync<PermissionDeniedException>();

        var chain = await rig.AuditOfAsync(TenantId.System);
        var uses = chain.Where(r => r.Action == AuditActions.RunsReadAllTenants).ToList();
        uses.Select(r => r.TargetId).Should().Equal("runs", "tenants");
        uses[0].Details["status"].Should().Be("Running");
        uses.Should().OnlyContain(r => r.ActorId == "user:ana" && r.ActorKind == AuditActorKinds.User);
        chain.Should().Contain(r => r.Action == AuditActions.AuthorizationRefused && r.Details["permission"] == Permissions.RunsReadAllTenants);
        (await rig.Audit.VerifyAsync(TenantId.System, AuditRange.All, Ct)).Intact.Should().BeTrue();
    }

    [Fact]
    public async Task A_background_services_scope_is_audited_once_per_process()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var access = ManagementAccess.Of(rig.Host.Services);

        var first = await access.ForServiceAsync("retention", Ct);
        var second = await access.ForServiceAsync("retention", Ct);

        second.Should().BeSameAs(first);
        (first.GrantedTo, first.Permission).Should().Be(("retention", "system"));
        var records = (await rig.AuditOfAsync(TenantId.System)).Where(r => r.Action == AuditActions.RunsReadAllTenants).ToList();
        records.Should().ContainSingle().Which.ActorKind.Should().Be(AuditActorKinds.System);
        records[0].Id.Should().Be(first.AuditRecordId);
    }

    [Fact]
    public void Nothing_on_the_run_path_takes_or_returns_a_scope_or_the_reader()
    {
        Type[] runPath = [typeof(IAgentRunner), typeof(RunHandle), typeof(IRunHost), typeof(IRunStepper), typeof(IRunSegment), typeof(ITenantDataStore)];
        var forbidden = new[] { typeof(ManagementScope), typeof(IManagementReader), typeof(ManagementScopeIssuer) };
        foreach (var type in runPath)
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            {
                var used = method.GetParameters().Select(p => p.ParameterType).Append(method.ReturnType).SelectMany(Flatten);
                used.Should().NotContain(forbidden, $"{type.Name}.{method.Name} is on the run path (TEN-14)");
            }
        }
    }

    private static IEnumerable<Type> Flatten(Type type) => type.IsGenericType ? [type, .. type.GetGenericArguments().SelectMany(Flatten)] : [type];
}

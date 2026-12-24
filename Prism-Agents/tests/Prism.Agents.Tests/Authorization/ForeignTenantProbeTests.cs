using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Tests.Management;

namespace Prism.Agents.Tests.Authorization;

/// <summary>WP-9.4, the security review's finding R-1 (T1, T15): <c>ITenantAdministration</c> takes the tenant from its argument, so a caller
/// without <c>data.delete</c> in another tenant must be refused the same way whether a run of that tenant exists or not, with no question asked
/// about the run, so that the answer is no oracle of another tenant's run ids; and the reserved tenant is refused by the members that erase
/// data, as it is by the others.</summary>
[Trait("Category", "Security")]
public sealed class ForeignTenantProbeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleting_another_tenants_run_is_refused_alike_whether_the_run_exists_or_not()
    {
        var authorizer = new MatrixAuthorizer(granted: (Permissions.DataDelete, TenantId.Default));
        await using var rig = await MatrixRig.CreateAsync(authorizer);
        var theirs = await rig.Host.CreateRunAsync(Callers.OtherTenant);
        var administration = rig.Host.Services.GetRequiredService<ITenantAdministration>();
        var other = new TenantId(Callers.OtherTenant);

        var existing = async () => await administration.DeleteRunAsync(rig.Caller, other, theirs.Id, Ct);
        var missing = async () => await administration.DeleteRunAsync(rig.Caller, other, RunId.New(rig.Host.Time), Ct);

        var first = (await existing.Should().ThrowAsync<PermissionDeniedException>()).Which;
        var second = (await missing.Should().ThrowAsync<PermissionDeniedException>()).Which;
        (first.Error.Code, second.Error.Code).Should().Be((AgentErrorCodes.AuthForbidden, AgentErrorCodes.AuthForbidden));
        first.Message.Should().Be(second.Message).And.NotContain(theirs.Id.Value);
        authorizer.Asked.Should().NotContain(a => a.ResourceKind == "run", "no question is asked about a run before the permission in its tenant is held");
        (await rig.Host.Services.GetRequiredService<Prism.Agents.Storage.IRunStore>().GetAsync(other, theirs.Id, Ct)).Should().NotBeNull("nothing was erased");
    }

    [Fact]
    public async Task A_run_of_the_callers_own_tenant_is_still_deleted_with_the_permission()
    {
        var authorizer = new MatrixAuthorizer(granted: (Permissions.DataDelete, TenantId.Default));
        await using var rig = await MatrixRig.CreateAsync(authorizer);
        var administration = rig.Host.Services.GetRequiredService<ITenantAdministration>();
        var missing = async () => await administration.DeleteRunAsync(rig.Caller, TenantId.Default, RunId.New(rig.Host.Time), Ct);

        (await missing.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound, "not found before forbidden, in a tenant the caller may act in");
        authorizer.Asked.Should().Contain(a => a.Permission == Permissions.DataDelete && a.ResourceKind == null);
    }

    [Fact]
    public async Task The_members_that_erase_data_refuse_the_reserved_tenant()
    {
        await using var rig = await MatrixRig.CreateAsync(new MatrixAuthorizer(allBut: "none"));
        var administration = rig.Host.Services.GetRequiredService<ITenantAdministration>();

        var calls = new Func<Task>[]
        {
            async () => await administration.DeleteRunAsync(rig.Caller, TenantId.System, rig.Run, Ct),
            async () => await administration.DeleteSessionAsync(rig.Caller, TenantId.System, rig.Session, Ct),
            async () => await administration.DeleteUserDataAsync(rig.Caller, TenantId.System, rig.User, Ct),
            async () => await administration.DeleteUserMemoryAsync(rig.Caller, TenantId.System, rig.User, Ct),
        };

        foreach (var call in calls)
        {
            await call.Should().ThrowAsync<ArgumentException>();
        }
    }
}

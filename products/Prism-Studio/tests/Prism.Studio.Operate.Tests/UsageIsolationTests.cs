using Prism.Studio.Kernel;
using Prism.Studio.Operate.Usage;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;
using static Prism.Studio.Operate.Tests.UsageRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.3: a workspace's administrator or owner reads that workspace's usage alone; a viewer, a builder and a key do not; the operator
/// reads every workspace's, as the system caller Prism Gateway requires for a sum across tenants, and only the operator. That the route admits
/// the operator alone is shown with the server (Server.Tests' UsageRoutesTests).</summary>
[Trait("Category", "Security")]
public sealed class UsageIsolationTests
{
    [Fact]
    public async Task Only_an_administrator_or_the_owner_reads_a_workspaces_usage()
    {
        var rig = new UsageRig().Seed();

        foreach (var role in new[] { WorkspaceRole.Viewer, WorkspaceRole.Builder })
        {
            (await rig.SumsAsync("model", role: role)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, role.ToString());
            (await rig.AsAsync(role, s => s.SeriesAsync(new UsageQuery(), Ct))).Error!.Code.Should().Be(StudioErrors.AuthForbidden, role.ToString());
        }

        foreach (var role in new[] { WorkspaceRole.Admin, WorkspaceRole.Owner })
        {
            (await rig.SumsAsync("model", role: role)).IsSuccess.Should().BeTrue(role.ToString());
        }

        using (WorkspaceContext.Begin(new Principal(Acme, "key:dev", PrincipalKind.Service).WithPermissions(PermissionMap.For(WorkspaceRole.Owner)), WorkspaceRole.Owner))
        {
            (await rig.Service().SumsAsync(new UsageQuery(), Ct)).Error!.Code.Should().Be(StudioErrors.AuthForbidden, "a key reads no usage");
        }

        (await rig.Service().SumsAsync(new UsageQuery(), Ct)).Error!.Code.Should().Be(StudioErrors.AuthRequired, "outside a workspace's scope there is no one to read for");
        rig.Models.SumRequests.Should().Be(2, "a refusal reads nothing of the ledger");
    }

    [Fact]
    public async Task An_administrator_sees_their_own_workspace_alone()
    {
        var rig = new UsageRig().Seed();

        var acme = (await rig.SumsAsync("model")).Value;
        acme.Total.Calls.Should().Be(15);
        acme.Total.InputTokens.Should().BeLessThan(18_000, "none of globex's 18,000 input tokens");

        var globex = (await rig.AsAsync(WorkspaceRole.Admin, s => s.SumsAsync(new UsageQuery { By = "model" }, Ct), Globex)).Value;
        globex.Total.Calls.Should().Be(2);
        globex.Rows.Select(r => r.Key).Should().BeEquivalentTo(["acme-ai/smart", "local/llama-4"]);
        (await rig.AsAsync(WorkspaceRole.Admin, s => s.SumsAsync(new UsageQuery { By = "app" }, Ct), Globex)).Value.Rows.Should()
            .ContainSingle(r => r.Key == UsageFolding.Other, "acme's links are not globex's");
    }

    [Fact]
    public async Task The_operator_sees_every_workspace_as_a_system_caller()
    {
        var rig = new UsageRig().Seed();

        var across = (await rig.Service().AcrossAsync(Ana, new UsageQuery(), Ct)).Value;
        across.Items.Select(i => (i.Key, i.Calls)).Should().Equal(("acme", 15L), ("globex", 2L));
        (await rig.Service().AcrossAsync(Ana, new UsageQuery { By = "workspace,model" }, Ct)).Value.Items.Sum(i => i.Calls).Should().Be(17);

        var caller = UsageService.Operator(Ana);
        caller.Kind.Should().Be(PrincipalKind.System, "Prism Gateway's authoriser in Studio's host allows a sum across tenants to a system caller only");
        caller.Subject.Should().Be("user:" + Ana.ToString("D"), "the gateway's audit record names the operator");
        caller.Permissions.Should().BeEquivalentTo(["gateway.usage.read_all_tenants"]);

        // A member's principal cannot sum across workspaces, whatever Studio asks.
        await FluentActions.Awaiting(async () => await rig.Models.SumUsageAsync(Member(WorkspaceRole.Owner).WithPermissions(["gateway.usage.read_all_tenants"]), new UsageSumRequest
        {
            From = rig.Time.GetUtcNow().AddDays(-30),
            To = rig.Time.GetUtcNow(),
            AllWorkspaces = true,
        }, Ct)).Should().ThrowAsync<PlaneException>();

        (await rig.Service().AcrossAsync(Ana, new UsageQuery { By = "app" }, Ct)).Error!.Code.Should().Be("studio.validation", "each workspace keeps its links to itself");
        (await rig.Service().AcrossAsync(Ana, new UsageQuery { Mode = "test" }, Ct)).Error!.Code.Should().Be("studio.validation");
    }
}

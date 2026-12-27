using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Members;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.3: a workspace's directory groups and the roles they hold in it, grants on resources, and the check that reads them (L08, sections
/// 3.1 and 3.2; L09, section 3.10).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PermissionRoutesTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_providers_group_gives_its_members_the_role_it_holds_here_until_the_role_is_taken_away()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (gina, ginaId) = await SignUpAsync(rig, "Gina");
        await MemberAsync(rig, adminId, "admin");

        var (added, group) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/groups", new { name = "Finance", source = "provider", role = "builder" });
        added.StatusCode.Should().Be(HttpStatusCode.Created, group.ToString());
        group.GetProperty("source").GetString().Should().Be("provider");
        group.GetProperty("role").GetString().Should().Be("builder");
        var id = group.GetProperty("id").GetString()!;

        // The provider sends Gina's membership (at sign-in or through SCIM); she holds the group's role.
        (await gina.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await ExecuteAsync(rig, "INSERT INTO prism_studio.group_members (group_id, user_id) VALUES (@g, @u)", ("g", Guid.Parse(id)), ("u", ginaId));
        (await gina.SendAsync(HttpMethod.Get, Acme)).Body.GetProperty("role").GetString().Should().Be("builder");
        (await gina.SendAsync(HttpMethod.Get, $"{Acme}/groups")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a builder does not manage groups");

        var (twice, taken) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/groups", new { name = "finance", source = "provider" });
        twice.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        taken.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("taken");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/groups", new { name = "Legal", source = "provider", members = new[] { ginaId.ToString() } }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a provider's group takes its members from the provider");

        var (cleared, unmapped) = await admin.SendAsync(HttpMethod.Patch, $"{Acme}/groups/{id}", new Dictionary<string, object?> { ["role"] = null });
        cleared.StatusCode.Should().Be(HttpStatusCode.OK, unmapped.ToString());
        unmapped.TryGetProperty("role", out var role).Should().Be(role.ValueKind == JsonValueKind.String);
        (await gina.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "the group holds no role here any more");
        var (_, list) = await admin.SendAsync(HttpMethod.Get, $"{Acme}/groups");
        list.GetProperty("items").EnumerateArray().Should().ContainSingle(g => g.GetProperty("id").GetString() == id, "the workspace still knows the group");

        (await admin.SendAsync(HttpMethod.Patch, $"{Acme}/groups/{id}", new { role = "admin" })).Body.GetProperty("role").GetString().Should().Be("admin");
        (await admin.SendAsync(HttpMethod.Patch, $"{Acme}/groups/{id}", new { role = "owner" })).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.SendAsync(HttpMethod.Delete, $"{Acme}/groups/{id}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/groups")).Body.GetProperty("items").GetArrayLength().Should().Be(0);
        (await gina.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var records = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, Ct)).Records.Select(r => r.Entry).ToList();
        records.Should().Contain(r => r.Action == "studio.group.added" && r.TargetKind == "group" && r.TargetId == id);
        records.Should().Contain(r => r.Action == "studio.group.changed" && r.TargetId == id);
        records.Should().Contain(r => r.Action == "studio.group.removed" && r.TargetId == id);
    }

    [Fact]
    public async Task Studios_own_group_has_its_members_set_here()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (rita, ritaId) = await SignUpAsync(rig, "Rita");
        var (_, samId) = await SignUpAsync(rig, "Sam");
        await MemberAsync(rig, adminId, "admin");

        var (added, group) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/groups", new { name = "Reviewers", source = "local", role = "viewer", members = new[] { ritaId.ToString() } });
        added.StatusCode.Should().Be(HttpStatusCode.Created, group.ToString());
        group.GetProperty("source").GetString().Should().Be("local");
        group.GetProperty("members").EnumerateArray().Select(m => m.GetString()).Should().Equal(ritaId.ToString());
        (await rita.SendAsync(HttpMethod.Get, Acme)).Body.GetProperty("role").GetString().Should().Be("viewer");

        var id = group.GetProperty("id").GetString()!;
        var (changed, after) = await admin.SendAsync(HttpMethod.Patch, $"{Acme}/groups/{id}", new { members = new[] { samId.ToString() } });
        changed.StatusCode.Should().Be(HttpStatusCode.OK, after.ToString());
        after.GetProperty("role").GetString().Should().Be("viewer", "leaving the role out keeps it");
        after.GetProperty("members").EnumerateArray().Select(m => m.GetString()).Should().Equal(samId.ToString());
        (await rita.SendAsync(HttpMethod.Get, Acme)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await admin.SendAsync(HttpMethod.Patch, $"{Acme}/groups/{id}", new { members = new[] { Guid.NewGuid().ToString() } }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a member is a person with an account");
    }

    [Fact]
    public async Task A_grant_gives_its_role_on_one_resource_and_its_owner_grants_it_on()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (bob, bobId) = await SignUpAsync(rig, "Bob");
        var (_, carolId) = await SignUpAsync(rig, "Carol");
        var (_, strangerId) = await SignUpAsync(rig, "Sam");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, bobId, "viewer");
        await MemberAsync(rig, carolId, "viewer");

        (await bob.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", carolId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (granted, grant) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", bobId, "owner"));
        granted.StatusCode.Should().Be(HttpStatusCode.Created, grant.ToString());
        grant.GetProperty("subject").GetProperty("name").GetString().Should().Be("Bob");
        grant.GetProperty("resource").GetProperty("kind").GetString().Should().Be("solution");

        // Bob owns the solution by his grant: he grants it on, and reads its grants, but nothing else.
        var (onward, carol) = await bob.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", carolId, "reader"));
        onward.StatusCode.Should().Be(HttpStatusCode.Created, carol.ToString());
        (await bob.SendAsync(HttpMethod.Get, $"{Acme}/grants?resourceKind=solution&resourceId=s1")).Body.GetProperty("items").GetArrayLength().Should().Be(2);
        (await bob.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await bob.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s2", carolId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (refused, problem) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", strangerId, "reader"));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("not_a_member");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", new { resourceKind = "galaxy", resourceId = "s1", subjectKind = "user", subjectId = carolId, role = "reader" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // A second grant to the same person on the same resource changes the role.
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", carolId, "editor"))).Body.GetProperty("role").GetString().Should().Be("editor");
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Body.GetProperty("items").GetArrayLength().Should().Be(2);

        (await bob.SendAsync(HttpMethod.Delete, $"{Acme}/grants/{carol.GetProperty("id").GetString()}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await bob.SendAsync(HttpMethod.Delete, $"{Acme}/grants/{Guid.NewGuid()}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var records = (await rig.Agents.QueryAuditAsync(Reader(), new AuditQuery { Limit = 500 }, Ct)).Records.Select(r => r.Entry).ToList();
        records.Should().Contain(r => r.Action == "studio.grant.added" && r.TargetKind == "solution" && r.TargetId == "s1" && r.ActorId == $"user:{bobId:D}");
        records.Should().Contain(r => r.Action == "studio.grant.removed" && r.TargetId == "s1");
    }

    [Fact]
    public async Task A_grant_to_a_group_on_a_solution_reaches_an_app_in_it_for_the_groups_members()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (_, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, vicId, "viewer");
        var (_, group) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/groups", new { name = "Support", source = "local", members = new[] { vicId.ToString() } });
        var groupId = group.GetProperty("id").GetString()!;

        var solution = new ResourceRef(ResourceKinds.Solution, "s1");
        var app = new ResourceRef(ResourceKinds.App, "a1") { Owner = adminId, Parent = solution };
        (await CheckAsync(rig, vicId, Permission.UseApps, app)).Should().BeFalse("the app is private and Vic holds no grant");

        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", new { resourceKind = "solution", resourceId = "s1", subjectKind = "group", subjectId = groupId, role = "editor" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await CheckAsync(rig, vicId, Permission.UseApps, app)).Should().BeTrue();
        (await CheckAsync(rig, vicId, Permission.Edit, app)).Should().BeTrue();
        (await CheckAsync(rig, vicId, Permission.SetLive, app)).Should().BeFalse("an editor does not make a version live");
        (await CheckAsync(rig, vicId, Permission.Edit, new ResourceRef(ResourceKinds.App, "a2") { Parent = new ResourceRef(ResourceKinds.Solution, "s2") })).Should().BeFalse();
        (await CheckAsync(rig, Guid.NewGuid(), Permission.Read, app with { Sharing = SharingScope.Workspace })).Should().BeFalse("one who is no member reads nothing");
    }

    // Another person's check, as a service asks it within a request of the workspace.
    private static async Task<bool> CheckAsync(ServerRig rig, Guid user, Permission permission, ResourceRef resource)
    {
        await using var scope = rig.App.Services.CreateAsyncScope();
        using (WorkspaceContext.Begin(new Principal(ServerRig.Acme, "user:owner", PrincipalKind.User), WorkspaceRole.Owner))
        {
            return await scope.ServiceProvider.GetRequiredService<IPermissionService>().CheckAsync(SessionPrincipals.For(ServerRig.Acme, user), permission, resource, Ct);
        }
    }

    private static object Grant(string solution, Guid user, string role) =>
        new { resourceKind = "solution", resourceId = solution, subjectKind = "user", subjectId = user, role };

    private static Principal Reader() => new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]);
}

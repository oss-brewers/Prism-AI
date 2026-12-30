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
        var s1 = await SolutionAsync(admin, "s1");
        await SolutionAsync(admin, "s2");

        (await bob.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", carolId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (granted, grant) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", Grant("s1", bobId, "owner"));
        granted.StatusCode.Should().Be(HttpStatusCode.Created, grant.ToString());
        grant.GetProperty("subject").GetProperty("name").GetString().Should().Be("Bob");
        grant.GetProperty("resource").GetProperty("kind").GetString().Should().Be("solution");
        grant.GetProperty("resource").GetProperty("id").GetString().Should().Be(s1, "a grant keeps the resource's identifier, whether it was named by it or by its slug");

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
        records.Should().Contain(r => r.Action == "studio.grant.added" && r.TargetKind == "solution" && r.TargetId == s1 && r.ActorId == $"user:{bobId:D}");
        records.Should().Contain(r => r.Action == "studio.grant.removed" && r.TargetId == s1);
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

        var solution = new ResourceRef(ResourceKinds.Solution, await SolutionAsync(admin, "s1"));
        var app = new ResourceRef(ResourceKinds.App, "a1") { Owner = adminId, Parent = solution };
        (await CheckAsync(rig, vicId, Permission.UseApps, app)).Should().BeFalse("the app is private and Vic holds no grant");

        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", new { resourceKind = "solution", resourceId = solution.Id, subjectKind = "group", subjectId = groupId, role = "editor" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await CheckAsync(rig, vicId, Permission.UseApps, app)).Should().BeTrue();
        (await CheckAsync(rig, vicId, Permission.Edit, app)).Should().BeTrue();
        (await CheckAsync(rig, vicId, Permission.SetLive, app)).Should().BeFalse("an editor does not make a version live");
        (await CheckAsync(rig, vicId, Permission.Edit, new ResourceRef(ResourceKinds.App, "a2") { Parent = new ResourceRef(ResourceKinds.Solution, "s2") })).Should().BeFalse();
        (await CheckAsync(rig, Guid.NewGuid(), Permission.Read, app with { Sharing = SharingScope.Workspace })).Should().BeFalse("one who is no member reads nothing");
    }

    [Fact]
    public async Task Whoever_made_a_resource_grants_on_it_and_an_owner_of_a_solution_grants_on_what_is_in_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        var (ben, benId) = await SignUpAsync(rig, "Ben");
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, beaId, "builder");
        await MemberAsync(rig, benId, "builder");
        await MemberAsync(rig, vicId, "viewer");

        // Bea makes a solution with a design and an app; she holds no grant on any of them, and no role that grants on everything.
        var solution = await SolutionAsync(bea, "desk");
        var (made, design) = await bea.SendAsync(HttpMethod.Post, $"{Acme}/solutions/desk/designs", new { slug = "helper", name = "Helper", kind = "agent" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, design.ToString());
        var designId = design.GetProperty("id").GetString()!;
        var (served, app) = await bea.SendAsync(HttpMethod.Post, $"{Acme}/apps", new { name = "Desk", kind = "api", design = "desk/helper" });
        served.StatusCode.Should().Be(HttpStatusCode.Created, app.ToString());
        var appId = app.GetProperty("id").GetString()!;

        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("solution", solution, vicId, "owner"))).Response.StatusCode.Should().Be(HttpStatusCode.Created, "she made the solution");
        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("design", designId, benId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Created, "she made the design");
        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("app", appId, benId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Created, "she made the app");
        (await bea.SendAsync(HttpMethod.Get, $"{Acme}/grants?resourceKind=solution&resourceId={solution}")).Body.GetProperty("items").GetArrayLength().Should().Be(1);

        // Ben made none of them and holds reader only: he neither grants on them nor reads their grants.
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("design", designId, vicId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ben.SendAsync(HttpMethod.Get, $"{Acme}/grants?resourceKind=app&resourceId={appId}")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Vic owns the solution by his grant, which reaches the design and the app in it: he grants on them, and removes a grant on one.
        var (onward, onDesign) = await vic.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("design", designId, benId, "editor"));
        onward.StatusCode.Should().Be(HttpStatusCode.Created, onDesign.ToString());
        (await vic.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("app", "desk", benId, "editor"))).Body.GetProperty("resource").GetProperty("id").GetString().Should().Be(appId, "an app is named by its slug too");
        (await vic.SendAsync(HttpMethod.Delete, $"{Acme}/grants/{onDesign.GetProperty("id").GetString()}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // A grant names a resource that exists: one who may grant is told it does not; one who may not is refused the same as on any other.
        var (missing, why) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("design", Guid.NewGuid().ToString(), vicId, "reader"));
        missing.StatusCode.Should().Be(HttpStatusCode.BadRequest, why.ToString());
        why.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("resourceId");
        why.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("unknown");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("solution", "nowhere", vicId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("solution", "nowhere", vicId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Managing an MCP server or a sandbox profile is no grant's to give.
        foreach (var kind in (string[])["mcp_server", "sandbox_profile"])
        {
            var (refused, problem) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On(kind, "anything", vicId, "editor"));
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
            problem.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("not_grantable");
        }

        // What is deleted takes its grants with it: the app's, then the solution's and its design's.
        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("design", designId, benId, "reader"))).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Body.GetProperty("items").GetArrayLength().Should().Be(3);
        (await bea.SendAsync(HttpMethod.Delete, $"{Acme}/apps/desk")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Body.GetProperty("items").EnumerateArray().Select(g => g.GetProperty("resource").GetProperty("kind").GetString())
            .Should().BeEquivalentTo("solution", "design");
        (await bea.SendAsync(HttpMethod.Delete, $"{Acme}/solutions/desk")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_grant_on_a_catalogue_item_lets_a_builder_change_it_and_without_one_a_builder_changes_only_their_own()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (admin, adminId) = await SignUpAsync(rig, "Ada");
        var (bea, beaId) = await SignUpAsync(rig, "Bea");
        var (ben, benId) = await SignUpAsync(rig, "Ben");
        var (vic, vicId) = await SignUpAsync(rig, "Vic");
        await MemberAsync(rig, adminId, "admin");
        await MemberAsync(rig, beaId, "builder");
        await MemberAsync(rig, benId, "builder");
        await MemberAsync(rig, vicId, "viewer");

        // A prompt is its maker's: another builder adds no version to it until its maker, who grants on it, makes them an editor.
        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/prompts/greeting/versions", new { text = "Hello." })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/prompts/greeting/versions", new { text = "Hi." })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "it is Bea's");
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("prompt", "greeting", benId, "editor"))).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (granted, grant) = await bea.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("prompt", "greeting", benId, "editor"));
        granted.StatusCode.Should().Be(HttpStatusCode.Created, grant.ToString());
        Guid.TryParse(grant.GetProperty("resource").GetProperty("id").GetString(), out _).Should().BeTrue("a catalogue item named by its slug is kept by its identifier");
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/prompts/greeting/versions", new { text = "Hi." })).Body.GetProperty("number").GetInt32().Should().Be(2);
        (await bea.SendAsync(HttpMethod.Post, $"{Acme}/prompts/greeting/versions", new { text = "Hello again." })).Response.StatusCode.Should().Be(HttpStatusCode.Created, "her own");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/prompts/greeting/versions", new { text = "Welcome." })).Response.StatusCode.Should().Be(HttpStatusCode.Created, "an administrator edits anyone's");
        (await vic.SendAsync(HttpMethod.Post, $"{Acme}/prompts/farewell/versions", new { text = "Bye." })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a viewer makes no prompt");

        // A tool is registered by an administrator. An editor's grant lets a builder change it, and an owner's delete it; the grants go with it.
        var body = new { slug = "orders-lookup", request = new { method = "GET", url = "https://orders.example/orders" } };
        var (registered, tool) = await admin.SendAsync(HttpMethod.Post, $"{Acme}/tools", body);
        registered.StatusCode.Should().Be(HttpStatusCode.Created, tool.ToString());
        var toolId = tool.GetProperty("id").GetString()!;
        var change = new { name = "Orders", request = new { method = "GET", url = "https://orders.example/v2/orders" } };
        (await ben.SendAsync(HttpMethod.Put, $"{Acme}/tools/orders-lookup", change)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("tool", toolId, benId, "editor"))).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var (changed, after) = await ben.SendAsync(HttpMethod.Put, $"{Acme}/tools/orders-lookup", change);
        changed.StatusCode.Should().Be(HttpStatusCode.OK, after.ToString());
        (await ben.SendAsync(HttpMethod.Delete, $"{Acme}/tools/orders-lookup")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "an editor does not delete");
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/tools/orders-lookup:disable")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "withholding a tool is an administrator's");
        (await ben.SendAsync(HttpMethod.Post, $"{Acme}/tools", new { slug = "another", request = new { method = "GET", url = "https://orders.example/" } }))
            .Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "registering a tool is an administrator's");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("tool", "orders-lookup", benId, "owner"))).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ben.SendAsync(HttpMethod.Delete, $"{Acme}/tools/orders-lookup")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await admin.SendAsync(HttpMethod.Get, $"{Acme}/grants")).Body.GetProperty("items").EnumerateArray().Select(g => g.GetProperty("resource").GetProperty("kind").GetString())
            .Should().Equal("prompt");
        (await admin.SendAsync(HttpMethod.Post, $"{Acme}/grants", On("tool", toolId, benId, "editor"))).Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the tool is not there any more");
    }

    private static async Task<string> SolutionAsync(Browser by, string slug)
    {
        var (made, solution) = await by.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug, name = slug });
        made.StatusCode.Should().Be(HttpStatusCode.Created, solution.ToString());
        return solution.GetProperty("id").GetString()!;
    }

    private static object On(string kind, string id, Guid user, string role) => new { resourceKind = kind, resourceId = id, subjectKind = "user", subjectId = user, role };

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

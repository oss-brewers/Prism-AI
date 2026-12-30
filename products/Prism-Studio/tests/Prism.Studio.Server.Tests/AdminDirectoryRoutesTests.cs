using System.Net;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>What the operator's directory screens read again (design 12, section 6.13): each directory group with the roles it holds in workspaces,
/// and the address of the SCIM endpoints, which the answer to making a provisioning token gives only once.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AdminDirectoryRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_operator_reads_each_group_with_the_roles_it_holds_in_workspaces()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await rig.WorkspaceAsync("active", "globex");
        var (member, memberId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Mia");
        await WorkspaceRoutesTests.MemberAsync(rig, memberId, "owner");
        var (engineers, guests) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await WorkspaceRoutesTests.ExecuteAsync(rig, """
            INSERT INTO prism_studio.groups (id, display_name, external_id, created_at, updated_at)
            VALUES (@e, 'Engineers', 'eng', now(), now()), (@g, 'Guests', 'guests', now(), now())
            """, ("e", engineers), ("g", guests));
        await WorkspaceRoutesTests.ExecuteAsync(rig, "INSERT INTO prism_studio.group_members (group_id, user_id) VALUES (@e, @u)", ("e", engineers), ("u", memberId));
        await WorkspaceRoutesTests.ExecuteAsync(rig, """
            INSERT INTO prism_studio.group_workspace_roles (group_id, workspace_id, role) VALUES (@e, 'globex', 'admin'), (@e, 'acme', 'builder')
            """, ("e", engineers));

        var (forbidden, problem) = await member.SendAsync(HttpMethod.Get, "/api/v1/admin/groups");
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        problem.GetProperty("code").GetString().Should().Be("studio.auth.forbidden");

        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);
        var (listed, groups) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/groups");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, groups.ToString());
        groups.EnumerateArray().Select(g => g.GetProperty("displayName").GetString()).Should().Equal("Engineers", "Guests");

        var first = groups[0];
        first.GetProperty("id").GetGuid().Should().Be(engineers);
        first.GetProperty("externalId").GetString().Should().Be("eng");
        first.GetProperty("memberCount").GetInt32().Should().Be(1);
        first.GetProperty("roles").EnumerateArray().Select(r => (r.GetProperty("workspace").GetString(), r.GetProperty("name").GetString(), r.GetProperty("role").GetString()))
            .Should().Equal(("acme", "acme", "builder"), ("globex", "globex", "admin"));
        groups[1].GetProperty("roles").GetArrayLength().Should().Be(0, "a group that holds no role says so with an empty list");
    }

    [Fact]
    public async Task The_operator_reads_the_address_of_the_scim_endpoints_again()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (member, _) = await WorkspaceRoutesTests.SignUpAsync(rig, "Mia");
        (await member.SendAsync(HttpMethod.Get, "/api/v1/admin/scim")).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await new Browser(rig.Client).SendAsync(HttpMethod.Get, "/api/v1/admin/scim")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);
        var (read, settings) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/scim");
        read.StatusCode.Should().Be(HttpStatusCode.OK, settings.ToString());
        var address = settings.GetProperty("scimBaseUrl").GetString()!;
        address.Should().StartWith("http").And.EndWith("/api/v1/scim/v2");

        // The same address the answer to making a token gives, once.
        var (made, token) = await op.SendAsync(HttpMethod.Post, "/api/v1/admin/scim/tokens", new { name = "Entra" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, token.ToString());
        token.GetProperty("scimBaseUrl").GetString().Should().Be(address);
        var (listed, tokens) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/scim/tokens");
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        tokens.ValueKind.Should().Be(JsonValueKind.Array, "the list of tokens is an array, so the address has a route of its own");
        tokens.GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task The_address_of_the_scim_endpoints_is_under_the_deployments_public_address_when_it_is_set()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, settings: new Dictionary<string, string?> { ["Prism:Studio:Identity:PublicBaseUrl"] = "https://studio.example/" });
        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);

        (await op.SendAsync(HttpMethod.Get, "/api/v1/admin/scim")).Body.GetProperty("scimBaseUrl").GetString().Should().Be("https://studio.example/api/v1/scim/v2");
        (await op.SendAsync(HttpMethod.Post, "/api/v1/admin/scim/tokens", new { name = "Okta" })).Body.GetProperty("scimBaseUrl").GetString()
            .Should().Be("https://studio.example/api/v1/scim/v2");
    }
}

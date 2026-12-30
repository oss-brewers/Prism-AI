using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>A directory's deletion of a person who alone owns a workspace (SCIM <c>DELETE /Users/{id}</c>): a workspace keeps an owner, so the
/// account is not deleted, as the operator's own deletion refuses it; what the directory means holds at once all the same, since the account
/// is deactivated and signs in no more. The answer is a SCIM conflict that names the workspaces, the deactivation is in the audit trail, and the
/// directory's next attempt deletes the account once the workspace has another owner.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ScimSoleOwnerTests(PostgreSqlFixture postgres)
{
    private const string Users = "/api/v1/scim/v2/Users";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_only_owner_of_a_workspace_is_deactivated_and_deleted_once_another_member_owns_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);
        var (made, token) = await op.SendAsync(HttpMethod.Post, "/api/v1/admin/scim/tokens", new { name = "Entra" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, token.ToString());
        var secret = token.GetProperty("secret").GetString()!;

        // A person the directory knows by their address comes to own the workspace alone.
        const string email = "olu@example.com";
        var (olu, id) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu", email);
        await WorkspaceRoutesTests.MemberAsync(rig, id, "owner");
        var (found, list) = await ScimAsync(rig, secret, HttpMethod.Get, Users + "?filter=" + Uri.EscapeDataString($"userName eq \"{email}\""));
        found.StatusCode.Should().Be(HttpStatusCode.OK, list.ToString());
        var scimId = list.GetProperty("Resources")[0].GetProperty("id").GetString()!;
        (await olu.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (refused, error) = await ScimAsync(rig, secret, HttpMethod.Delete, $"{Users}/{scimId}");

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, error.ToString());
        error.GetProperty("schemas")[0].GetString().Should().Be("urn:ietf:params:scim:api:messages:2.0:Error");
        error.GetProperty("detail").GetString().Should().Contain("\"acme\"").And.Contain("deactivated");

        // The account still exists, deactivated: its session is over, and the directory reads it as inactive.
        (await olu.SendAsync(HttpMethod.Get, "/api/v1/me")).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var (read, user) = await ScimAsync(rig, secret, HttpMethod.Get, $"{Users}/{scimId}");
        read.StatusCode.Should().Be(HttpStatusCode.OK, user.ToString());
        user.GetProperty("active").GetBoolean().Should().BeFalse();

        // The audit trail says what was done in place of the deletion, and why.
        var record = (await AdminUserRoutesTests.SystemRecordsAsync(rig)).Should().ContainSingle(r => r.Action == "studio.identity.scim.user_deactivated").Subject;
        record.TargetId.Should().Be(scimId);
        record.Details["reason"].Should().Be("studio.account.owns_workspaces");
        record.Details["workspaces"].Should().Be("acme");
        (await AdminUserRoutesTests.SystemRecordsAsync(rig)).Should().NotContain(r => r.Action == "studio.identity.scim.user_delete", "nothing was deleted");

        // Another member owns the workspace now: the directory's next attempt deletes the account.
        var (_, second) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ada");
        await WorkspaceRoutesTests.MemberAsync(rig, second, "owner");
        (await ScimAsync(rig, secret, HttpMethod.Delete, $"{Users}/{scimId}")).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ScimAsync(rig, secret, HttpMethod.Get, $"{Users}/{scimId}")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AdminUserRoutesTests.SystemRecordsAsync(rig)).Should().ContainSingle(r => r.Action == "studio.identity.scim.user_delete");
    }

    private static async Task<(HttpResponseMessage Response, JsonElement Body)> ScimAsync(ServerRig rig, string secret, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, new MediaTypeHeaderValue("application/scim+json"));
        }

        var response = await rig.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response, text.Length > 0 && text[0] == '{' ? JsonElement.Parse(text) : default);
    }
}

using System.Net;
using System.Text.Json.Nodes;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The SCIM 2.0 endpoints of FR-ID-007 (RFC 7643, RFC 7644) as an identity provider calls them (WP-10.1): users created,
/// found by <c>userName</c>, paged, replaced, patched as Entra ID and Okta send patches, deactivated and deleted; groups
/// created and their members changed, mapped by an administrator to workspace roles that follow at once; the
/// provisioning token the only credential that opens them. The subset covered is the one documented in the
/// administration guide.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class ScimConformanceTests(PostgresFixture server) : IAsyncLifetime
{
    private IdentityApiHost _host = null!;
    private HttpClient _client = null!;
    private string _token = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await IdentityApiHost.StartAsync(server);
        _client = _host.Client();
        var administrator = await _host.SignUpAsync("Operator");
        _token = (await _host.SendAsync(new CreateScimTokenCommand(administrator.Id, "Entra ID", null))).Value.Secret;
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Create__makes_an_account_without_a_password__and_answers_the_resource_with_its_location()
    {
        var created = await ScimAsync(HttpMethod.Post, "/Users", UserBody("ada@example.com", "Ada Lovelace", "entra-ada"));
        var resource = await ScimRequests.ReadAsync(created);
        var id = resource["id"]!.GetValue<string>();
        var signsInWithPassword = await _host.WithContextAsync(async context => (await context.Users.FindAsync([UserId.Parse(id)], Cancellation))!.PasswordHash is not null);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Content.Headers.ContentType!.MediaType.Should().Be("application/scim+json");
        created.Headers.Location!.ToString().Should().EndWith($"/api/v1/scim/v2/Users/{id}");
        resource["schemas"]![0]!.GetValue<string>().Should().Be(ScimSchemas.User);
        resource["userName"]!.GetValue<string>().Should().Be("ada@example.com");
        resource["externalId"]!.GetValue<string>().Should().Be("entra-ada");
        resource["displayName"]!.GetValue<string>().Should().Be("Ada Lovelace");
        resource["active"]!.GetValue<bool>().Should().BeTrue();
        resource["meta"]!["resourceType"]!.GetValue<string>().Should().Be("User");
        signsInWithPassword.Should().BeFalse("a provisioned account signs in through the identity provider");
    }

    [Fact]
    public async Task Create__an_address_taken_already__is_a_uniqueness_error()
    {
        await ScimAsync(HttpMethod.Post, "/Users", UserBody("taken@example.com", "First"));

        var again = await ScimAsync(HttpMethod.Post, "/Users", UserBody("TAKEN@example.com", "Second"));
        var error = await ScimRequests.ReadAsync(again);

        again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        error["schemas"]![0]!.GetValue<string>().Should().Be(ScimSchemas.Error);
        error["scimType"]!.GetValue<string>().Should().Be("uniqueness");
        error["status"]!.GetValue<string>().Should().Be("409");
    }

    [Fact]
    public async Task Filter__finds_a_user_by_userName_without_regard_to_case__or_finds_none()
    {
        await ScimAsync(HttpMethod.Post, "/Users", UserBody("grace@example.com", "Grace Hopper", "entra-grace"));

        var found = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("userName eq \"Grace@Example.com\"")));
        var byExternal = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("externalId eq \"entra-grace\"")));
        var none = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("userName eq \"nobody@example.com\"")));
        var unsupported = await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("userName eq \"a\" or userName eq \"b\""));

        found["schemas"]![0]!.GetValue<string>().Should().Be(ScimSchemas.ListResponse);
        found["totalResults"]!.GetValue<int>().Should().Be(1);
        found["Resources"]![0]!["userName"]!.GetValue<string>().Should().Be("grace@example.com");
        byExternal["totalResults"]!.GetValue<int>().Should().Be(1);
        none["totalResults"]!.GetValue<int>().Should().Be(0);
        none["Resources"]!.AsArray().Should().BeEmpty();
        unsupported.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ScimRequests.ReadAsync(unsupported))["scimType"]!.GetValue<string>().Should().Be("invalidFilter");
    }

    [Fact]
    public async Task Pagination__startIndex_and_count_page_the_list_with_the_total()
    {
        for (var index = 0; index < 5; index++)
        {
            await ScimAsync(HttpMethod.Post, "/Users", UserBody($"page{index}@example.com", $"Page {index}"));
        }

        var all = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString("userName sw \"page\"")));
        var second = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?startIndex=3&count=2&filter=" + Uri.EscapeDataString("userName sw \"page\"")));
        var counted = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?count=0"));

        all["totalResults"]!.GetValue<int>().Should().Be(5);
        second["totalResults"]!.GetValue<int>().Should().Be(5);
        second["startIndex"]!.GetValue<int>().Should().Be(3);
        second["itemsPerPage"]!.GetValue<int>().Should().Be(2);
        second["Resources"]!.AsArray().Select(user => user!["userName"]!.GetValue<string>()).Should().Equal("page2@example.com", "page3@example.com");
        counted["itemsPerPage"]!.GetValue<int>().Should().Be(0, "count=0 asks for the total only");
        counted["totalResults"]!.GetValue<int>().Should().BeGreaterThanOrEqualTo(6);
    }

    [Fact]
    public async Task Replace__changes_the_address_and_the_name__and_a_taken_address_is_refused()
    {
        var id = await CreateUserAsync("linus@example.com", "Linus");
        await CreateUserAsync("other@example.com", "Other");

        var replaced = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Put, $"/Users/{id}", UserBody("linus.t@example.com", "Linus Torvalds", "entra-linus")));
        var taken = await ScimAsync(HttpMethod.Put, $"/Users/{id}", UserBody("other@example.com", "Linus"));
        var missing = await ScimAsync(HttpMethod.Put, $"/Users/{UserId.New()}", UserBody("x@example.com", "X"));

        replaced["userName"]!.GetValue<string>().Should().Be("linus.t@example.com");
        replaced["emails"]![0]!["value"]!.GetValue<string>().Should().Be("linus.t@example.com");
        replaced["displayName"]!.GetValue<string>().Should().Be("Linus Torvalds");
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Patch__deactivates_as_Entra_ID_sends_it__ends_the_sessions__and_reactivates_as_Okta_sends_it()
    {
        var account = await _host.SignUpAsync("Leaver");

        var deactivated = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Patch, $"/Users/{account.Id}", Patch(("Replace", "active", JsonValue.Create("False")))));
        var session = await account.Browser.GetAsync("/api/v1/me");
        var (_, signIn) = await _host.SignInAsync(account.Email);
        var reactivated = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Patch, $"/Users/{account.Id}", Patch(("replace", null, new JsonObject { ["active"] = true }))));
        var (_, again) = await _host.SignInAsync(account.Email);

        deactivated["active"]!.GetValue<bool>().Should().BeFalse();
        session.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "deactivation ends the sessions");
        signIn.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        reactivated["active"]!.GetValue<bool>().Should().BeTrue();
        again.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Patch__an_existing_account__is_taken_over_with_its_userName_and_externalId()
    {
        var account = await _host.SignUpAsync("Local");
        var found = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Users?filter=" + Uri.EscapeDataString($"userName eq \"{account.Email}\"")));

        var patched = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Patch, $"/Users/{account.Id}", Patch(("add", "externalId", JsonValue.Create("entra-local")), ("replace", "name.givenName", JsonValue.Create("Lo")), ("replace", "name.familyName", JsonValue.Create("Cal")))));

        found["totalResults"]!.GetValue<int>().Should().Be(1, "an account the provider did not make is found by its address");
        patched["externalId"]!.GetValue<string>().Should().Be("entra-local");
        patched["userName"]!.GetValue<string>().Should().Be(account.Email);
    }

    [Fact]
    public async Task Delete__deletes_the_account__which_is_then_not_found()
    {
        var id = await CreateUserAsync("gone@example.com", "Gone");

        var deleted = await ScimAsync(HttpMethod.Delete, $"/Users/{id}");
        var read = await ScimAsync(HttpMethod.Get, $"/Users/{id}");

        deleted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        read.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ScimRequests.ReadAsync(read))["status"]!.GetValue<string>().Should().Be("404");
    }

    [Fact]
    public async Task Groups__mapped_to_a_role__make_their_members_members_and_follow_every_change()
    {
        var owner = await _host.SignUpAsync("TeamOwner");
        var team = await IdentityApiHost.ReadAsync<WorkspaceResponse>(await owner.Browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Research")));
        var ada = await CreateUserAsync("ada.group@example.com", "Ada");
        var bob = await CreateUserAsync("bob.group@example.com", "Bob");
        var created = await ScimAsync(HttpMethod.Post, "/Groups", new { schemas = new[] { ScimSchemas.Group }, displayName = "Researchers", externalId = "entra-researchers", members = new[] { new { value = ada } } });
        var group = Guid.Parse((await ScimRequests.ReadAsync(created))["id"]!.GetValue<string>());

        var before = await RolesAsync(team.Id);
        var mapped = await _host.SendAsync(new SetGroupRolesCommand(group, [new GroupRoleRequest(team.Id, "editor")]));
        var afterMapping = await RolesAsync(team.Id);
        await ScimAsync(HttpMethod.Patch, $"/Groups/{group}", Patch(("Add", "members", new JsonArray(new JsonObject { ["value"] = bob }))));
        var afterAdd = await RolesAsync(team.Id);
        await ScimAsync(HttpMethod.Patch, $"/Groups/{group}", Patch(("Remove", $"members[value eq \"{ada}\"]", null)));
        var afterRemove = await RolesAsync(team.Id);
        await _host.SendAsync(new SetGroupRolesCommand(group, [new GroupRoleRequest(team.Id, "viewer")]));
        var afterDemotion = await RolesAsync(team.Id);
        await ScimAsync(HttpMethod.Delete, $"/Groups/{group}");
        var afterDelete = await RolesAsync(team.Id);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        before.Should().NotContainKey(ada);
        mapped.Value.Roles.Should().ContainSingle().Which.Should().Be(new GroupRoleResponse(team.Id, "editor", "Research"));
        afterMapping.Should().Contain(ada, "editor").And.NotContainKey(bob);
        afterAdd.Should().Contain(bob, "editor");
        afterRemove.Should().NotContainKey(ada).And.Contain(bob, "editor");
        afterDemotion.Should().Contain(bob, "viewer");
        afterDelete.Should().NotContainKey(bob).And.Contain(owner.Id.ToString(), "owner", "the owner was never the group's to manage");
    }

    [Fact]
    public async Task Groups__leave_a_member_added_by_hand_as_they_are__and_grant_the_highest_role_of_several()
    {
        var owner = await _host.SignUpAsync("Lead");
        var team = await IdentityApiHost.ReadAsync<WorkspaceResponse>(await owner.Browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Ops")));
        var manual = await _host.SignUpAsync("Manual");
        var invitation = await IdentityApiHost.ReadAsync<InvitationResponse>(await owner.Browser.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest(manual.Email, "viewer")));
        await manual.Browser.PostAsync($"/api/v1/invitations/{invitation.Link!.Split("token=")[1]}/accept", null);
        var carol = await CreateUserAsync("carol@example.com", "Carol");
        var viewers = await GroupAsync("Viewers", manual.Id.ToString(), carol);
        var admins = await GroupAsync("Admins", carol);

        await _host.SendAsync(new SetGroupRolesCommand(viewers, [new GroupRoleRequest(team.Id, "viewer")]));
        await _host.SendAsync(new SetGroupRolesCommand(admins, [new GroupRoleRequest(team.Id, "admin")]));
        var roles = await RolesAsync(team.Id);
        await ScimAsync(HttpMethod.Delete, $"/Groups/{viewers}");
        var after = await RolesAsync(team.Id);

        roles.Should().Contain(carol, "admin", "the highest role of the user's groups wins");
        after.Should().Contain(manual.Id.ToString(), "viewer", "a member added by hand stays, whatever the groups do");
        after.Should().Contain(carol, "admin");
    }

    [Fact]
    public async Task Groups__filter_by_displayName__and_leave_out_members_when_asked()
    {
        var dana = await CreateUserAsync("dana@example.com", "Dana");
        await GroupAsync("Finance", dana);

        var found = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Groups?excludedAttributes=members&filter=" + Uri.EscapeDataString("displayName eq \"finance\"")));
        var withMembers = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/Groups?filter=" + Uri.EscapeDataString("displayName eq \"Finance\"")));
        var duplicate = await ScimAsync(HttpMethod.Post, "/Groups", new { displayName = "Finance" });

        found["totalResults"]!.GetValue<int>().Should().Be(1);
        found["Resources"]![0]!.AsObject().ContainsKey("members").Should().BeFalse();
        withMembers["Resources"]![0]!["members"]![0]!["value"]!.GetValue<string>().Should().Be(dana);
        duplicate.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_group_member_who_is_not_a_user__is_an_invalid_value()
    {
        var created = await ScimAsync(HttpMethod.Post, "/Groups", new { displayName = "Ghosts", members = new[] { new { value = UserId.New().ToString() } } });

        created.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ScimRequests.ReadAsync(created))["scimType"]!.GetValue<string>().Should().Be("invalidValue");
    }

    [Fact]
    public async Task Only_a_provisioning_token__opens_the_endpoints__and_a_revoked_one_no_longer()
    {
        var account = await _host.SignUpAsync("NotAProvider");
        account.Browser.Headers.Remove("Origin");

        var anonymous = await ScimRequests.SendAsync(_client, HttpMethod.Get, "/Users", token: null);
        var forged = await ScimRequests.SendAsync(_client, HttpMethod.Get, "/Users", token: _token[..^4] + "AAAA");
        var session = await account.Browser.GetAsync("/api/v1/scim/v2/Users");
        var tokenElsewhere = await ScimRequests.SendAsync(_client, HttpMethod.Get, "/../../me", _token);
        var discovery = await ScimRequests.ReadAsync(await ScimAsync(HttpMethod.Get, "/ServiceProviderConfig"));
        var spare = (await _host.SendAsync(new CreateScimTokenCommand(account.Id, "Spare", null))).Value;
        await _host.SendAsync(new RevokeScimTokenCommand(spare.Token.Id));
        var revoked = await ScimRequests.SendAsync(_client, HttpMethod.Get, "/Users", spare.Secret);

        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await ScimRequests.ReadAsync(anonymous))["schemas"]![0]!.GetValue<string>().Should().Be(ScimSchemas.Error);
        forged.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        session.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a session cookie opens no SCIM endpoint");
        tokenElsewhere.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a provisioning token opens nothing but the SCIM endpoints");
        discovery["patch"]!["supported"]!.GetValue<bool>().Should().BeTrue();
        discovery["filter"]!["supported"]!.GetValue<bool>().Should().BeTrue();
        revoked.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private async Task<HttpResponseMessage> ScimAsync(HttpMethod method, string path, object? body = null) =>
        await ScimRequests.SendAsync(_client, method, path, _token, body);

    private async Task<string> CreateUserAsync(string email, string name)
    {
        var created = await ScimAsync(HttpMethod.Post, "/Users", UserBody(email, name));
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        return (await ScimRequests.ReadAsync(created))["id"]!.GetValue<string>();
    }

    private async Task<Guid> GroupAsync(string name, params string[] members)
    {
        var created = await ScimAsync(HttpMethod.Post, "/Groups", new { schemas = new[] { ScimSchemas.Group }, displayName = name, members = members.Select(member => new { value = member }).ToArray() });
        created.StatusCode.Should().Be(HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Cancellation));
        return Guid.Parse((await ScimRequests.ReadAsync(created))["id"]!.GetValue<string>());
    }

    // The members of a workspace by user id, with their roles, as the database has them.
    private Task<Dictionary<string, string>> RolesAsync(WorkspaceId workspace) =>
        _host.WithContextAsync(async context =>
        {
            var members = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(context.Memberships.Where(member => member.WorkspaceId == workspace), Cancellation);
            return members.ToDictionary(member => member.UserId.ToString(), member => member.Role.ToWireName());
        });

    private static object UserBody(string email, string name, string? externalId = null) => new Dictionary<string, object?>
    {
        ["schemas"] = new[] { ScimSchemas.User },
        ["userName"] = email,
        ["externalId"] = externalId,
        ["active"] = true,
        ["displayName"] = name,
        ["name"] = new { formatted = name },
        ["emails"] = new[] { new { value = email, type = "work", primary = true } },
    };

    private static JsonObject Patch(params (string Op, string? Path, JsonNode? Value)[] operations) => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.PatchOp),
        ["Operations"] = new JsonArray([.. operations.Select(operation =>
        {
            var node = new JsonObject { ["op"] = operation.Op };
            if (operation.Path is not null)
            {
                node["path"] = operation.Path;
            }

            if (operation.Value is not null)
            {
                node["value"] = operation.Value;
            }

            return (JsonNode)node;
        })]),
    };
}

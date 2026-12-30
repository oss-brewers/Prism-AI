using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Identity.Application;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The SCIM user and group services of FR-ID-007 called as the endpoints call them, on PostgreSQL: the filters each
/// resource supports, the refusals of a request without what a resource needs, the patches of every attribute kept,
/// and the protection of the last platform administrator. The routes and the token are covered by
/// <see cref="ScimConformanceTests"/>.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class ScimServiceTests(PostgresFixture server) : IAsyncLifetime
{
    private const string BaseUrl = "https://rag.example.test/api/v1/scim/v2";
    private const string Password = "a long enough passphrase";

    private IdentityHarness _harness = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _harness = await IdentityHarness.CreateAsync(server, ("Prism:Studio:Identity:Registration", "Open"));

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Theory]
    [InlineData("userName eq")]
    [InlineData("title eq \"Engineer\"")]
    public async Task Users_list__an_unparseable_filter_or_an_attribute_it_cannot_filter_by__is_an_invalid_filter(string filter)
    {
        var listed = await UsersAsync(users => users.ListAsync(filter, ScimPage.Of(null, null), BaseUrl, Cancellation));

        listed.Status.Should().Be(400);
        listed.Body!["scimType"]!.GetValue<string>().Should().Be("invalidFilter");
    }

    [Fact]
    public async Task Users_list__filters_by_id_address_activity_and_name()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada Lovelace");
        await CreateUserAsync("bob@example.com", "Bob Builder", active: false);

        var byId = await NamesAsync($"id eq \"{ada}\"");
        var byBadId = await NamesAsync("id eq \"not-an-id\"");
        var byEmail = await NamesAsync("emails eq \"BOB@example.com\"");
        var byEmailValue = await NamesAsync("emails.value eq \"ada@example.com\"");
        var inactive = await NamesAsync("active eq false");
        var byName = await NamesAsync("displayName co \"lovelace\"");
        var byFormatted = await NamesAsync("name.formatted sw \"Bob\"");
        var byExternalId = await NamesAsync("externalId pr");

        byId.Should().Equal("ada@example.com");
        byBadId.Should().BeEmpty();
        byEmail.Should().Equal("bob@example.com");
        byEmailValue.Should().Equal("ada@example.com");
        inactive.Should().Equal("bob@example.com");
        byName.Should().Equal("ada@example.com");
        byFormatted.Should().Equal("bob@example.com");
        byExternalId.Should().BeEmpty("no user was given an external id");
    }

    [Theory]
    [InlineData("not-an-id")]
    [InlineData(null)]
    public async Task Users_get__an_id_that_is_not_a_user__is_not_found(string? id)
    {
        var read = await UsersAsync(users => users.GetAsync(id ?? UserId.New().ToString(), BaseUrl, Cancellation));

        read.Status.Should().Be(404);
    }

    [Theory]
    [InlineData("""{ "displayName": "Nobody" }""")]
    [InlineData("""{ "userName": "   " }""")]
    [InlineData("""{ "userName": "ada" }""")]
    [InlineData("""{ "userName": "ada", "emails": [{ "value": "not an address" }] }""")]
    public async Task Users_create__without_a_userName_or_an_address__is_an_invalid_value(string body)
    {
        var created = await UsersAsync(users => users.CreateAsync(Json(body), BaseUrl, Cancellation));

        created.Status.Should().Be(400);
        created.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
    }

    [Fact]
    public async Task Users_create__an_inactive_user__named_by_the_given_and_family_names__with_the_work_address()
    {
        var created = await UsersAsync(users => users.CreateAsync(Json("""
            {
              "userName": "  carol  ",
              "active": "false",
              "name": { "givenName": "Carol", "familyName": "Shaw" },
              "emails": [{ "value": "carol.home@example.com", "type": "home" }, { "value": "carol@example.com", "type": "Work" }]
            }
            """), BaseUrl, Cancellation));

        created.Status.Should().Be(201);
        created.Body!["userName"]!.GetValue<string>().Should().Be("carol", "the userName is kept as the provider gave it, trimmed");
        created.Body["emails"]![0]!["value"]!.GetValue<string>().Should().Be("carol@example.com");
        created.Body["displayName"]!.GetValue<string>().Should().Be("Carol Shaw");
        created.Body["active"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Users_replace__an_unknown_user__or_a_body_without_a_userName_or_an_address__is_refused()
    {
        var id = await CreateUserAsync("dana@example.com", "Dana");

        var unknown = await UsersAsync(users => users.ReplaceAsync("not-an-id", Json("""{ "userName": "x@example.com" }"""), BaseUrl, Cancellation));
        var nameless = await UsersAsync(users => users.ReplaceAsync(id, Json("""{ "displayName": "Dana" }"""), BaseUrl, Cancellation));
        var addressless = await UsersAsync(users => users.ReplaceAsync(id, Json("""{ "userName": "dana" }"""), BaseUrl, Cancellation));

        unknown.Status.Should().Be(404);
        nameless.Status.Should().Be(400);
        addressless.Status.Should().Be(400);
        addressless.Body!["detail"]!.GetValue<string>().Should().Contain("email address");
    }

    [Fact]
    public async Task Users_replace__active_true__enables_a_disabled_account()
    {
        var id = await CreateUserAsync("erin@example.com", "Erin", active: false);

        var replaced = await UsersAsync(users => users.ReplaceAsync(id, Json("""{ "userName": "erin@example.com", "active": true }"""), BaseUrl, Cancellation));

        replaced.Status.Should().Be(200);
        replaced.Body!["active"]!.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public async Task Users_patch__refuses_an_unknown_user__a_body_without_operations__and_an_operation_without_a_path_or_an_object()
    {
        var id = await CreateUserAsync("fay@example.com", "Fay");

        var unknown = await UsersAsync(users => users.PatchAsync(UserId.New().ToString(), Patch(("replace", "active", JsonValue.Create(false))), BaseUrl, Cancellation));
        var syntax = await UsersAsync(users => users.PatchAsync(id, Json("""{ "schemas": [] }"""), BaseUrl, Cancellation));
        var value = await UsersAsync(users => users.PatchAsync(id, Patch(("replace", null, JsonValue.Create("Fay"))), BaseUrl, Cancellation));

        unknown.Status.Should().Be(404);
        syntax.Body!["scimType"]!.GetValue<string>().Should().Be("invalidSyntax");
        value.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
    }

    [Fact]
    public async Task Users_patch__a_name_too_long__or_an_address_another_account_has__is_refused()
    {
        var id = await CreateUserAsync("gus@example.com", "Gus");
        await CreateUserAsync("taken@example.com", "Taken");

        var longName = await UsersAsync(users => users.PatchAsync(id, Patch(("replace", "displayName", JsonValue.Create(new string('g', 300)))), BaseUrl, Cancellation));
        var taken = await UsersAsync(users => users.PatchAsync(id, Patch(("replace", "emails[primary eq true].value", JsonValue.Create("taken@example.com"))), BaseUrl, Cancellation));

        longName.Status.Should().Be(400);
        longName.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
        longName.Body["detail"]!.GetValue<string>().Should().StartWith("Enter a name of 1 to", "the detail is the domain's own message");
        taken.Status.Should().Be(409);
        taken.Body!["scimType"]!.GetValue<string>().Should().Be("uniqueness");
    }

    [Fact]
    public async Task Users_deactivate_and_delete__keep_the_last_platform_administrator__but_not_one_of_two()
    {
        var first = await RegisterAdministratorAsync("root@example.com");

        var deactivated = await UsersAsync(users => users.PatchAsync(first, Patch(("replace", "active", JsonValue.Create(false))), BaseUrl, Cancellation));
        var deleted = await UsersAsync(users => users.DeleteAsync(first, Cancellation));
        await RegisterAdministratorAsync("second@example.com");
        var withAnother = await UsersAsync(users => users.PatchAsync(first, Patch(("replace", "active", JsonValue.Create(false))), BaseUrl, Cancellation));

        deactivated.Status.Should().Be(400);
        deactivated.Body!["scimType"]!.GetValue<string>().Should().Be("mutability");
        deleted.Status.Should().Be(409, "the last platform administrator is not deleted");
        withAnother.Status.Should().Be(200);
        withAnother.Body!["active"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Users_delete__publishes_user_deleted_in_its_transaction__and_a_refused_deletion_publishes_nothing()
    {
        var administrator = await RegisterAdministratorAsync("root@example.com");
        var user = await CreateUserAsync("ana@example.com", "Ana");

        (await UsersAsync(users => users.DeleteAsync(administrator, Cancellation))).Status.Should().Be(409);
        (await UserDeletedEventsAsync()).Should().BeEmpty("the last platform administrator is not deleted, so nothing is announced");

        (await UsersAsync(users => users.DeleteAsync(user, Cancellation))).Status.Should().Be(204);
        var (workspace, payload) = (await UserDeletedEventsAsync()).Should().ContainSingle().Subject;
        workspace.Should().BeNull("an account belongs to no workspace");
        var id = UserId.Parse(user).Value;
        JsonNode.Parse(payload)!["userId"]!.GetValue<string>().Should().Be(id.ToString("D"), "the person as the workspaces' memberships name them");
        (await _harness.CountAsync($"SELECT count(*) FROM users WHERE id = '{id}' AND status = 'Deleted'")).Should().Be(1);
    }

    [Fact]
    public async Task Users_delete__the_only_owner_of_a_workspace__is_deactivated_and_not_deleted__until_the_workspace_has_another_owner()
    {
        // The Workspaces module answers which workspaces a person alone owns; here a stand-in does.
        var owned = new OwnedWorkspaces();
        await using var harness = await IdentityHarness.ForDatabaseAsync(_harness.Database,
            services => services.Replace(ServiceDescriptor.Singleton<Contracts.IAccountWorkspaces>(owned)), ("Prism:Studio:Identity:Registration", "Open"));
        Task<ScimOutcome> Delete(string user) => harness.WithScopeAsync(services => services.GetRequiredService<ScimUserService>().DeleteAsync(user, Cancellation));
        var user = await CreateUserAsync("owner@example.com", "Olu");
        var id = UserId.Parse(user).Value;
        owned.Alone[id] = ["Acme", "Globex"];

        var refused = await Delete(user);

        refused.Status.Should().Be(409, "a workspace keeps an owner");
        refused.Body!["detail"]!.GetValue<string>().Should().Contain("\"Acme\", \"Globex\"").And.Contain("deactivated");
        refused.DeactivatedOwnerOf.Should().Equal("Acme", "Globex");
        (await _harness.CountAsync($"SELECT count(*) FROM users WHERE id = '{id}' AND status = 'Disabled'")).Should().Be(1, "the person signs in no more, as the directory means");
        (await UserDeletedEventsAsync()).Should().BeEmpty("nothing was deleted, so no erasure starts");

        // The directory tries again: still refused, and nothing more to deactivate or record.
        var again = await Delete(user);
        again.Status.Should().Be(409);
        again.DeactivatedOwnerOf.Should().BeNull();

        // Another member owns the workspaces now: the directory's next attempt deletes the account.
        owned.Alone.Clear();
        (await Delete(user)).Status.Should().Be(204);
        (await _harness.CountAsync($"SELECT count(*) FROM users WHERE id = '{id}' AND status = 'Deleted'")).Should().Be(1);
        (await UserDeletedEventsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Users_delete__the_last_platform_administrator_who_alone_owns_a_workspace__is_left_as_they_are()
    {
        var owned = new OwnedWorkspaces();
        await using var harness = await IdentityHarness.ForDatabaseAsync(_harness.Database,
            services => services.Replace(ServiceDescriptor.Singleton<Contracts.IAccountWorkspaces>(owned)), ("Prism:Studio:Identity:Registration", "Open"));
        var administrator = await RegisterAdministratorAsync("root@example.com");
        var id = UserId.Parse(administrator).Value;
        owned.Alone[id] = ["Acme"];

        var refused = await harness.WithScopeAsync(services => services.GetRequiredService<ScimUserService>().DeleteAsync(administrator, Cancellation));

        refused.Status.Should().Be(409);
        refused.DeactivatedOwnerOf.Should().BeNull();
        (await _harness.CountAsync($"SELECT count(*) FROM users WHERE id = '{id}' AND status = 'Active'")).Should().Be(1, "the platform keeps an active administrator");
    }

    private sealed class OwnedWorkspaces : Contracts.IAccountWorkspaces
    {
        public Dictionary<Guid, IReadOnlyList<string>> Alone { get; } = [];

        public ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<Contracts.UserWorkspace>>> OfAsync(IReadOnlyCollection<Guid> users, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Contracts.UserWorkspace>>>(new Dictionary<Guid, IReadOnlyList<Contracts.UserWorkspace>>());

        public ValueTask<IReadOnlyList<string>> OwnedAloneAsync(Guid user, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Alone.TryGetValue(user, out var names) ? names : []);

        public ValueTask<IReadOnlyDictionary<Guid, IReadOnlyList<Contracts.GroupWorkspaceRole>>> RolesOfGroupsAsync(IReadOnlyCollection<Guid> groups, CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<Contracts.GroupWorkspaceRole>>>(new Dictionary<Guid, IReadOnlyList<Contracts.GroupWorkspaceRole>>());
    }

    // The outbox's rows of identity.user_deleted, read in the system scope that a row of no workspace needs.
    private async Task<List<(string? Workspace, string Payload)>> UserDeletedEventsAsync()
    {
        await using var connection = new Npgsql.NpgsqlConnection(_harness.Database);
        await connection.OpenAsync(Cancellation);
        await using var transaction = await connection.BeginTransactionAsync(Cancellation);
        await using (var system = new Npgsql.NpgsqlCommand("SELECT set_config('prism.system_scope', 'on', true)", connection, transaction))
        {
            await system.ExecuteNonQueryAsync(Cancellation);
        }

        await using var read = new Npgsql.NpgsqlCommand("SELECT workspace_id, payload::text FROM prism_studio.outbox_messages WHERE type = @type", connection, transaction);
        read.Parameters.AddWithValue("type", Contracts.UserDeleted.EventType);
        await using var reader = await read.ExecuteReaderAsync(Cancellation);
        var rows = new List<(string? Workspace, string Payload)>();
        while (await reader.ReadAsync(Cancellation))
        {
            rows.Add((reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    [Fact]
    public async Task Users_delete__an_unknown_user__is_not_found()
    {
        var deleted = await UsersAsync(users => users.DeleteAsync("not-an-id", Cancellation));

        deleted.Status.Should().Be(404);
    }

    [Theory]
    [InlineData("displayName eq")]
    [InlineData("title eq \"Ops\"")]
    public async Task Groups_list__an_unparseable_filter_or_an_attribute_it_cannot_filter_by__is_an_invalid_filter(string filter)
    {
        var listed = await GroupsAsync(groups => groups.ListAsync(filter, ScimPage.Of(null, null), true, BaseUrl, Cancellation));

        listed.Status.Should().Be(400);
        listed.Body!["scimType"]!.GetValue<string>().Should().Be("invalidFilter");
    }

    [Fact]
    public async Task Groups_list__filters_by_id_external_id_and_member()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada");
        var bob = await CreateUserAsync("bob@example.com", "Bob");
        var research = await CreateGroupAsync("Research", "entra-research", ada);
        await CreateGroupAsync("Sales", null, bob);

        var byId = await GroupNamesAsync($"id eq \"{research}\"");
        var byBadId = await GroupNamesAsync("id eq \"not-a-guid\"");
        var byExternalId = await GroupNamesAsync("externalId eq \"entra-research\"");
        var byMember = await GroupNamesAsync($"members eq \"{bob}\"");
        var byMemberValue = await GroupNamesAsync($"members[value eq \"{ada}\"]");
        var withoutMembers = await GroupsAsync(groups => groups.ListAsync(null, ScimPage.Of(null, null), false, BaseUrl, Cancellation));

        byId.Should().Equal("Research");
        byBadId.Should().BeEmpty();
        byExternalId.Should().Equal("Research");
        byMember.Should().Equal("Sales");
        byMemberValue.Should().Equal("Research");
        withoutMembers.Body!["Resources"]!.AsArray().Should().HaveCount(2).And.AllSatisfy(group => group!.AsObject().ContainsKey("members").Should().BeFalse());
    }

    [Fact]
    public async Task Groups_get__an_id_that_is_not_a_group__is_not_found__and_members_are_left_out_when_asked()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada");
        var group = await CreateGroupAsync("Research", null, ada);

        var notGuid = await GroupsAsync(groups => groups.GetAsync("not-a-guid", true, BaseUrl, Cancellation));
        var unknown = await GroupsAsync(groups => groups.GetAsync(IdFactory.System.NewGuid().ToString(), true, BaseUrl, Cancellation));
        var bare = await GroupsAsync(groups => groups.GetAsync(group.ToString(), false, BaseUrl, Cancellation));
        var full = await GroupsAsync(groups => groups.GetAsync(group.ToString(), true, BaseUrl, Cancellation));

        notGuid.Status.Should().Be(404);
        unknown.Status.Should().Be(404);
        bare.Body!.AsObject().ContainsKey("members").Should().BeFalse();
        full.Body!["members"]![0]!["display"]!.GetValue<string>().Should().Be("ada@example.com");
    }

    [Theory]
    [InlineData("""{ "displayName": "  " }""")]
    [InlineData("""{ "displayName": "Ghosts", "members": [{ "value": "not-an-id" }] }""")]
    public async Task Groups_create__without_a_name_or_with_a_member_who_is_not_a_user__is_an_invalid_value(string body)
    {
        var created = await GroupsAsync(groups => groups.CreateAsync(Json(body), BaseUrl, Cancellation));

        created.Status.Should().Be(400);
        created.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
    }

    [Fact]
    public async Task Groups_create__takes_members_given_as_plain_ids__or_a_single_member()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada");
        var bob = await CreateUserAsync("bob@example.com", "Bob");

        var listed = await GroupsAsync(groups => groups.CreateAsync(Json($$"""{ "displayName": "Plain", "members": ["{{ada}}", "{{bob}}", "{{ada}}"] }"""), BaseUrl, Cancellation));
        var single = await GroupsAsync(groups => groups.CreateAsync(Json($$"""{ "displayName": "Single", "members": { "value": "{{bob}}" } }"""), BaseUrl, Cancellation));

        listed.Status.Should().Be(201);
        listed.Body!["members"]!.AsArray().Select(member => member!["value"]!.GetValue<string>()).Should().BeEquivalentTo([ada, bob], "a member named twice is a member once");
        single.Body!["members"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task Groups_replace__renames__sets_the_external_id__and_replaces_the_members__or_refuses()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada");
        var bob = await CreateUserAsync("bob@example.com", "Bob");
        var group = (await CreateGroupAsync("Research", null, ada)).ToString();

        var unknown = await GroupsAsync(groups => groups.ReplaceAsync(IdFactory.System.NewGuid().ToString(), Json("""{ "displayName": "X" }"""), BaseUrl, Cancellation));
        var nameless = await GroupsAsync(groups => groups.ReplaceAsync(group, Json("""{ "displayName": "" }"""), BaseUrl, Cancellation));
        var ghost = await GroupsAsync(groups => groups.ReplaceAsync(group, Json($$"""{ "displayName": "R", "members": [{ "value": "{{UserId.New()}}" }] }"""), BaseUrl, Cancellation));
        var replaced = await GroupsAsync(groups => groups.ReplaceAsync(group, Json($$"""{ "displayName": "Research and Development", "externalId": " entra-rd ", "members": [{ "value": "{{bob}}" }] }"""), BaseUrl, Cancellation));

        unknown.Status.Should().Be(404);
        nameless.Status.Should().Be(400);
        ghost.Status.Should().Be(400);
        ghost.Body!["detail"]!.GetValue<string>().Should().StartWith("No user has the id");
        replaced.Status.Should().Be(200);
        replaced.Body!["displayName"]!.GetValue<string>().Should().Be("Research and Development");
        replaced.Body["externalId"]!.GetValue<string>().Should().Be("entra-rd");
        replaced.Body["members"]!.AsArray().Select(member => member!["value"]!.GetValue<string>()).Should().Equal(bob);
    }

    [Fact]
    public async Task Groups_patch__refuses_an_unknown_group__a_body_without_operations__and_a_name_removed_or_empty()
    {
        var group = (await CreateGroupAsync("Research", null)).ToString();

        var unknown = await GroupsAsync(groups => groups.PatchAsync("not-a-guid", Patch(("replace", "displayName", JsonValue.Create("X"))), BaseUrl, Cancellation));
        var syntax = await GroupsAsync(groups => groups.PatchAsync(group, Json("""{ "Operations": [{ "op": "move" }] }"""), BaseUrl, Cancellation));
        var removed = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("remove", "displayName", null)), BaseUrl, Cancellation));
        var empty = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("replace", "displayName", JsonValue.Create(" "))), BaseUrl, Cancellation));

        unknown.Status.Should().Be(404);
        syntax.Body!["scimType"]!.GetValue<string>().Should().Be("invalidSyntax");
        removed.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
        empty.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
    }

    [Fact]
    public async Task Groups_patch__renames_and_sets_the_external_id_by_path_or_by_an_object__and_ignores_what_it_does_not_keep()
    {
        var group = (await CreateGroupAsync("Research", "entra-research")).ToString();

        var renamed = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("replace", "displayName", JsonValue.Create("R&D")), ("add", "urn:example:extension:costCentre", JsonValue.Create("42"))), BaseUrl, Cancellation));
        var cleared = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("remove", "externalId", null)), BaseUrl, Cancellation));
        var byObject = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("replace", null, new JsonObject { ["displayName"] = "Research", ["externalId"] = "okta-research" })), BaseUrl, Cancellation));

        renamed.Body!["displayName"]!.GetValue<string>().Should().Be("R&D");
        cleared.Body!["externalId"].Should().BeNull();
        byObject.Body!["displayName"]!.GetValue<string>().Should().Be("Research");
        byObject.Body["externalId"]!.GetValue<string>().Should().Be("okta-research");
    }

    [Fact]
    public async Task Groups_patch__adds_replaces_and_removes_members__and_refuses_a_member_who_is_not_a_user_or_a_bad_member_path()
    {
        var ada = await CreateUserAsync("ada@example.com", "Ada");
        var bob = await CreateUserAsync("bob@example.com", "Bob");
        var carol = await CreateUserAsync("carol@example.com", "Carol");
        var group = (await CreateGroupAsync("Research", null, ada)).ToString();

        var added = await MembersAfterAsync(group, ("add", "members", Members(bob, carol)));
        var removedByValue = await MembersAfterAsync(group, ("remove", "members", Members(bob)));
        var replaced = await MembersAfterAsync(group, ("replace", "members", Members(bob)));
        var removedAll = await MembersAfterAsync(group, ("remove", "members", null));
        var ghost = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("add", "members", Members(UserId.New().ToString()))), BaseUrl, Cancellation));
        var badPath = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("remove", "members[display eq \"Ada\"]", null)), BaseUrl, Cancellation));
        var badId = await GroupsAsync(groups => groups.PatchAsync(group, Patch(("remove", "members[value eq \"not-an-id\"]", null)), BaseUrl, Cancellation));

        added.Should().BeEquivalentTo([ada, bob, carol]);
        removedByValue.Should().BeEquivalentTo([ada, carol]);
        replaced.Should().Equal(bob);
        removedAll.Should().BeEmpty();
        ghost.Body!["scimType"]!.GetValue<string>().Should().Be("invalidValue");
        badPath.Body!["scimType"]!.GetValue<string>().Should().Be("invalidPath");
        badId.Body!["scimType"]!.GetValue<string>().Should().Be("invalidPath");
    }

    [Fact]
    public async Task Groups_delete__an_unknown_group__is_not_found()
    {
        var deleted = await GroupsAsync(groups => groups.DeleteAsync("not-a-guid", Cancellation));

        deleted.Status.Should().Be(404);
    }

    private Task<ScimOutcome> UsersAsync(Func<ScimUserService, Task<ScimOutcome>> call) =>
        _harness.WithScopeAsync(services => call(services.GetRequiredService<ScimUserService>()));

    private Task<ScimOutcome> GroupsAsync(Func<ScimGroupService, Task<ScimOutcome>> call) =>
        _harness.WithScopeAsync(services => call(services.GetRequiredService<ScimGroupService>()));

    private async Task<string> CreateUserAsync(string email, string name, bool active = true)
    {
        var created = await UsersAsync(users => users.CreateAsync(new JsonObject
        {
            ["userName"] = email,
            ["displayName"] = name,
            ["active"] = active,
            ["emails"] = new JsonArray(new JsonObject { ["value"] = email, ["primary"] = true }),
        }, BaseUrl, Cancellation));
        created.Status.Should().Be(201, created.Body?.ToJsonString());
        return created.Body!["id"]!.GetValue<string>();
    }

    private async Task<string> RegisterAdministratorAsync(string email)
    {
        var registered = await _harness.SendAsync(new RegisterUserCommand(email, Password, "Administrator"));
        var id = registered.Value.Created!.Value;
        await _harness.CountAsync($"UPDATE users SET is_operator = true WHERE id = '{id.Value}'");
        return id.ToString();
    }

    private async Task<Guid> CreateGroupAsync(string name, string? externalId, params string[] members)
    {
        var created = await GroupsAsync(groups => groups.CreateAsync(new JsonObject
        {
            ["displayName"] = name,
            ["externalId"] = externalId,
            ["members"] = Members(members),
        }, BaseUrl, Cancellation));
        created.Status.Should().Be(201, created.Body?.ToJsonString());
        return Guid.Parse(created.Body!["id"]!.GetValue<string>());
    }

    private async Task<List<string>> NamesAsync(string filter)
    {
        var listed = await UsersAsync(users => users.ListAsync(filter, ScimPage.Of(null, null), BaseUrl, Cancellation));
        listed.Status.Should().Be(200, listed.Body?.ToJsonString());
        return [.. listed.Body!["Resources"]!.AsArray().Select(user => user!["userName"]!.GetValue<string>())];
    }

    private async Task<List<string>> GroupNamesAsync(string filter)
    {
        var listed = await GroupsAsync(groups => groups.ListAsync(filter, ScimPage.Of(null, null), true, BaseUrl, Cancellation));
        listed.Status.Should().Be(200, listed.Body?.ToJsonString());
        return [.. listed.Body!["Resources"]!.AsArray().Select(group => group!["displayName"]!.GetValue<string>())];
    }

    private async Task<List<string>> MembersAfterAsync(string group, (string Op, string? Path, JsonNode? Value) operation)
    {
        var patched = await GroupsAsync(groups => groups.PatchAsync(group, Patch(operation), BaseUrl, Cancellation));
        patched.Status.Should().Be(200, patched.Body?.ToJsonString());
        return [.. patched.Body!["members"]!.AsArray().Select(member => member!["value"]!.GetValue<string>())];
    }

    private static JsonArray Members(params string[] ids) => new([.. ids.Select(id => (JsonNode)new JsonObject { ["value"] = id })]);

    private static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text)!;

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

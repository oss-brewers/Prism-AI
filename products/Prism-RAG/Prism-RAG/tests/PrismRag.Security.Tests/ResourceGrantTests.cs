using System.Net;
using System.Text.Json;
using PrismRag.Abstractions.Access;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// Explicit grants through the routes (FR-ID-024; design document 07, section 3.1; WP-10.2): a grant makes a private
/// dataset another member's to read, lists it for them, and lets them do what its role allows; granting again changes the
/// role, revoking takes it all back; a grant takes precedence over the sharing scope and the member's role; a grant to a
/// group reaches its members who belong to the workspace and no one else; and only who may change the dataset's sharing
/// scope manages its grants.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class ResourceGrantTests(PostgresFixture server) : IAsyncLifetime
{
    private SecurityHost _host = null!;
    private Caller _alice = null!;
    private Caller _bob = null!;
    private Caller _carol = null!;
    private WorkspaceId _team;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server);
        _alice = await _host.SignUpAsync("alice");
        _bob = await _host.SignUpAsync("bob");
        _carol = await _host.SignUpAsync("carol");
        _team = await SecurityHost.TeamAsync(_alice, $"Grants-{IdFactory.System.NewGuid():N}", (_bob, "viewer"), (_carol, "viewer"));
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_grant__makes_a_private_dataset_readable_and_listed__granting_again_changes_its_role__and_revoking_takes_it_back()
    {
        var (dataset, name) = await KnowledgeSeeds.DatasetAsync(_alice, _team, "private");

        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a private dataset of another member does not exist for Bob");

        var granted = await GrantAsync(_alice, dataset, GrantPrincipalKinds.User, _bob.User.ToString(), "viewer");
        var listed = await ListedAsync(_bob);
        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.OK);
        listed.Should().Contain(name);
        (await RenameAsync(_bob, dataset)).Should().Be(HttpStatusCode.Forbidden, "a viewer grant reads only");
        (await _carol.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound, "the grant names Bob only");

        var again = await GrantAsync(_alice, dataset, GrantPrincipalKinds.User, _bob.User.ToString(), "editor");
        (await RenameAsync(_bob, dataset)).Should().Be(HttpStatusCode.OK, "an editor grant changes it");
        again.GetProperty("id").GetGuid().Should().Be(granted.GetProperty("id").GetGuid(), "granting a principal again changes its grant");
        (await GrantsAsync(_alice, dataset)).Should().ContainSingle().Which.GetProperty("role").GetString().Should().Be("editor");

        using var revoked = await _alice.SendAsync(HttpMethod.Delete, $"/api/v1/datasets/{dataset}/grants/{granted.GetProperty("id").GetGuid()}", workspace: _team);
        revoked.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ListedAsync(_bob)).Should().NotContain(name);
        (await _alice.SendAsync(HttpMethod.Delete, $"/api/v1/datasets/{dataset}/grants/{granted.GetProperty("id").GetGuid()}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound, "a grant revoked once is gone");
    }

    [Fact]
    public async Task A_grant__takes_precedence_over_the_sharing_scope_and_the_role__and_an_admin_grant_manages_the_datasets_access()
    {
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(_alice, _team, "workspace");

        (await RenameAsync(_bob, dataset)).Should().Be(HttpStatusCode.Forbidden, "a viewer reads a shared dataset only");
        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}/grants", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only who may change its sharing scope manages its grants");

        await GrantAsync(_alice, dataset, GrantPrincipalKinds.User, _bob.User.ToString(), "editor");
        (await RenameAsync(_bob, dataset)).Should().Be(HttpStatusCode.OK);
        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}/grants", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await GrantAsync(_alice, dataset, GrantPrincipalKinds.User, _bob.User.ToString(), "admin");
        (await GrantsAsync(_bob, dataset)).Should().ContainSingle();
        await GrantAsync(_bob, dataset, GrantPrincipalKinds.User, _carol.User.ToString(), "viewer");
        (await GrantsAsync(_alice, dataset)).Select(grant => grant.GetProperty("principalName").GetString()).Should().Contain(name => name!.Contains(_carol.Email, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_grant_to_a_group__reaches_its_members_in_the_workspace__and_no_one_else()
    {
        var dave = await _host.SignUpAsync("dave");
        var group = IdFactory.System.NewGuid();
        var name = $"Finance {group:N}";
        await _host.ScalarAsync<int>("INSERT INTO groups (id, display_name, created_at, updated_at) VALUES (@id, @name, now(), now()) RETURNING 1", ("id", group), ("name", name));
        await _host.ScalarAsync<int>("INSERT INTO group_members (group_id, user_id) VALUES (@group, @bob), (@group, @dave) RETURNING 1", ("group", group), ("bob", _bob.User.Value), ("dave", dave.User.Value));
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(_alice, _team, "private");

        using var groups = await _alice.SendAsync(HttpMethod.Get, $"/api/v1/groups?search={Uri.EscapeDataString(name[..10])}", workspace: _team);
        (await groups.Content.ReadAsStringAsync(Cancellation)).Should().Contain(group.ToString());
        var granted = await GrantAsync(_alice, dataset, GrantPrincipalKinds.Group, group.ToString(), "viewer");

        granted.GetProperty("principalName").GetString().Should().Be(name);
        (await _bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.OK, "Bob is in the group");
        (await _carol.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound, "Carol is not");
        (await dave.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team)).StatusCode.Should().Be(HttpStatusCode.NotFound, "Dave is in the group but not in the workspace");
    }

    [Fact]
    public async Task A_grant__names_a_member_or_a_known_group__with_the_role_of_a_grant()
    {
        var stranger = await _host.SignUpAsync("stranger");
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(_alice, _team, "private");

        using var notMember = await _alice.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest(GrantPrincipalKinds.User, stranger.User.ToString(), "viewer"), _team);
        using var unknownGroup = await _alice.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest(GrantPrincipalKinds.Group, IdFactory.System.NewGuid().ToString(), "viewer"), _team);
        using var owner = await _alice.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest(GrantPrincipalKinds.User, _bob.User.ToString(), "owner"), _team);
        using var kind = await _alice.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest("team", _bob.User.ToString(), "viewer"), _team);

        (await SecurityHost.CodeOfAsync(notMember)).Should().Be(GrantErrorCodes.NotAMember);
        (await SecurityHost.CodeOfAsync(unknownGroup)).Should().Be(GrantErrorCodes.UnknownGroup);
        owner.IsSuccessStatusCode.Should().BeFalse("a grant is viewer, editor or admin");
        kind.IsSuccessStatusCode.Should().BeFalse("a grant names a user or a group");
        (await GrantsAsync(_alice, dataset)).Should().BeEmpty();
    }

    private async Task<JsonElement> GrantAsync(Caller by, string dataset, string kind, string principal, string role)
    {
        using var response = await by.SendAsync(HttpMethod.Post, $"/api/v1/datasets/{dataset}/grants", new ResourceGrantRequest(kind, principal, role), _team);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        return await SecurityHost.ReadAsync<JsonElement>(response);
    }

    private async Task<List<JsonElement>> GrantsAsync(Caller by, string dataset)
    {
        using var response = await by.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}/grants", workspace: _team);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        return [.. (await SecurityHost.ReadAsync<JsonElement>(response)).EnumerateArray()];
    }

    private async Task<List<string>> ListedAsync(Caller caller)
    {
        using var response = await caller.SendAsync(HttpMethod.Get, "/api/v1/datasets?limit=100", workspace: _team);
        return [.. (await SecurityHost.ReadAsync<JsonElement>(response)).GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()!)];
    }

    private async Task<HttpStatusCode> RenameAsync(Caller caller, string dataset)
    {
        using var read = await caller.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: _team);
        var tag = read.Headers.ETag?.ToString();
        using var renamed = await caller.SendAsync(HttpMethod.Patch, $"/api/v1/datasets/{dataset}", new { description = $"changed {IdFactory.System.NewGuid():N}" }, _team, tag);
        return renamed.StatusCode;
    }
}

using System.Net;
using System.Net.Http.Headers;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// A workspace that requires a second factor (FR-ID-005) through the routes (WP-10.1): a member without one is blocked
/// — every request in the workspace is answered 403 <c>workspace.mfa_required</c>, by header or by route — and let in
/// once they set one up; a key is blocked while its owner has none; only an owner with a second factor may require it,
/// and a personal workspace cannot. Signing in with a second factor is the password, then the code.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class WorkspaceMfaPolicyTests(PostgresFixture server) : IAsyncLifetime
{
    private IdentityApiHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await IdentityApiHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_member_without_a_second_factor__is_blocked__by_header_and_by_route__and_let_in_after_setting_one_up()
    {
        var (owner, member, team) = await TeamRequiringMfaAsync();

        member.Browser.Workspace = team;
        var byHeader = await member.Browser.GetAsync($"/api/v1/workspaces/{team}/members");
        member.Browser.Workspace = null;
        var byRoute = await member.Browser.GetAsync($"/api/v1/workspaces/{team}/members");
        var listed = await IdentityApiHost.ReadAsync<List<WorkspaceResponse>>(await member.Browser.GetAsync("/api/v1/workspaces"));
        await IdentityApiHost.EnrolTotpAsync(member.Browser);
        member.Browser.Workspace = team;
        var after = await member.Browser.GetAsync($"/api/v1/workspaces/{team}/members");
        var ownerSees = await owner.Browser.GetAsync($"/api/v1/workspaces/{team}/members");

        byHeader.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await IdentityApiHost.CodeOfAsync(byHeader)).Should().Be(WorkspaceErrorCodes.MfaRequired);
        byRoute.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a workspace a route names is checked too");
        listed.Should().ContainSingle(workspace => workspace.Id == team).Which.RequireMfa.Should().BeTrue("the member still sees the workspace, and why it is closed");
        after.StatusCode.Should().Be(HttpStatusCode.OK, "the session was opened again with the second factor");
        ownerSees.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_session_opened_without_the_second_factor__is_ended_when_one_is_set_up__and_the_next_sign_in_asks_for_it()
    {
        var (_, member, team) = await TeamRequiringMfaAsync();
        var (other, _) = await _host.SignInAsync(member.Email);
        await other.RefreshAntiforgeryAsync();

        var (secret, _) = await IdentityApiHost.EnrolTotpAsync(member.Browser);
        var stale = await other.GetAsync("/api/v1/me");
        var (fresh, password) = await _host.SignInAsync(member.Email);
        var methods = await IdentityApiHost.ReadAsync<SecondFactorMethodsResponse>(await fresh.GetAsync("/api/v1/auth/second-factor"));
        var before = await fresh.GetAsync("/api/v1/me");
        var wrong = await fresh.PostAsync("/api/v1/auth/second-factor", new SecondFactorRequest(SecondFactorMethods.Totp, "000000"));
        var right = await fresh.PostAsync("/api/v1/auth/second-factor", new SecondFactorRequest(SecondFactorMethods.Totp, IdentityApiHost.NextCode(secret)));
        fresh.Workspace = team;
        var inside = await fresh.GetAsync($"/api/v1/workspaces/{team}/members");

        stale.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "setting up the first second factor ends the sessions opened without it");
        password.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await IdentityApiHost.CodeOfAsync(password)).Should().Be(IdentityErrorCodes.SecondFactorRequired);
        methods.Methods.Should().BeEquivalentTo([SecondFactorMethods.Totp, SecondFactorMethods.RecoveryCode]);
        before.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "no session until the second factor");
        (await IdentityApiHost.CodeOfAsync(wrong)).Should().Be(IdentityErrorCodes.SecondFactorInvalid);
        right.StatusCode.Should().Be(HttpStatusCode.NoContent);
        inside.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_recovery_code__finishes_a_sign_in_once()
    {
        var account = await _host.SignUpAsync("Recovering");
        var (_, codes) = await IdentityApiHost.EnrolTotpAsync(account.Browser);

        var (first, _) = await _host.SignInAsync(account.Email);
        var used = await first.PostAsync("/api/v1/auth/second-factor", new SecondFactorRequest(SecondFactorMethods.RecoveryCode, codes[0]));
        var (second, _) = await _host.SignInAsync(account.Email);
        var again = await second.PostAsync("/api/v1/auth/second-factor", new SecondFactorRequest(SecondFactorMethods.RecoveryCode, codes[0]));

        used.StatusCode.Should().Be(HttpStatusCode.NoContent);
        again.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await IdentityApiHost.CodeOfAsync(again)).Should().Be(IdentityErrorCodes.SecondFactorInvalid);
    }

    [Fact]
    public async Task A_second_factor_without_a_waiting_sign_in__is_refused_as_expired()
    {
        var browser = await _host.BrowserAsync();

        var answer = await browser.PostAsync("/api/v1/auth/second-factor", new SecondFactorRequest(SecondFactorMethods.Totp, "123456"));

        answer.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await IdentityApiHost.CodeOfAsync(answer)).Should().Be(IdentityErrorCodes.SecondFactorExpired);
    }

    [Fact]
    public async Task A_key__is_blocked_while_its_owner_has_no_second_factor()
    {
        var owner = await _host.SignUpAsync("KeyOwner");
        await IdentityApiHost.EnrolTotpAsync(owner.Browser);
        var member = await _host.SignUpAsync("KeyMember");
        var team = await TeamAsync(owner, member);
        member.Browser.Workspace = team;
        var created = await IdentityApiHost.ReadAsync<CreatedApiKeyResponse>(await member.Browser.PostAsync("/api/v1/api-keys", new CreateApiKeyRequest("ci", ["admin"])));
        await RequireAsync(owner, team);
        using var client = _host.Client();

        var blocked = await KeyGetAsync(client, created.Secret, team);
        await IdentityApiHost.EnrolTotpAsync(member.Browser);
        var admitted = await KeyGetAsync(client, created.Secret, team);

        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await IdentityApiHost.CodeOfAsync(blocked)).Should().Be(WorkspaceErrorCodes.MfaRequired);
        admitted.StatusCode.Should().Be(HttpStatusCode.OK, "the owner's new second factor evicted the cached decision");
    }

    [Fact]
    public async Task Only_an_owner_with_a_second_factor__may_require_one__and_a_personal_workspace_cannot()
    {
        var owner = await _host.SignUpAsync("Careful");
        var admin = await _host.SignUpAsync("Admin");
        var team = await TeamAsync(owner, admin, "admin");
        var personal = (await IdentityApiHost.ReadAsync<List<WorkspaceResponse>>(await owner.Browser.GetAsync("/api/v1/workspaces"))).Single(workspace => workspace.IsPersonal);

        var withoutFactor = await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true));
        await IdentityApiHost.EnrolTotpAsync(owner.Browser);
        var byAdmin = await admin.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true));
        var byOwner = await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true));
        var onPersonal = await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{personal.Id}/mfa-policy", new WorkspaceMfaPolicyRequest(true));

        withoutFactor.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IdentityApiHost.CodeOfAsync(withoutFactor)).Should().Be(WorkspaceErrorCodes.MfaEnrolFirst);
        byAdmin.StatusCode.Should().Be(HttpStatusCode.Forbidden, "requiring a second factor is the owner's");
        (await IdentityApiHost.ReadAsync<WorkspaceResponse>(byOwner)).RequireMfa.Should().BeTrue();
        onPersonal.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await IdentityApiHost.CodeOfAsync(onPersonal)).Should().Be(WorkspaceErrorCodes.PersonalFixed);
    }

    [Fact]
    public async Task Turning_the_requirement_off__lets_the_member_in_again()
    {
        var (owner, member, team) = await TeamRequiringMfaAsync();
        member.Browser.Workspace = team;
        var blocked = await member.Browser.GetAsync($"/api/v1/workspaces/{team}/members");

        (await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(false))).StatusCode.Should().Be(HttpStatusCode.OK);
        var admitted = await member.Browser.GetAsync($"/api/v1/workspaces/{team}/members");

        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        admitted.StatusCode.Should().Be(HttpStatusCode.OK, "the change evicted the members' cached decisions");
    }

    private async Task<(TestAccount Owner, TestAccount Member, WorkspaceId Team)> TeamRequiringMfaAsync()
    {
        var owner = await _host.SignUpAsync("Owner");
        await IdentityApiHost.EnrolTotpAsync(owner.Browser);
        var member = await _host.SignUpAsync("Member");
        var team = await TeamAsync(owner, member);
        await RequireAsync(owner, team);
        return (owner, member, team);
    }

    private static async Task RequireAsync(TestAccount owner, WorkspaceId team)
    {
        var required = await owner.Browser.SendAsync(HttpMethod.Put, $"/api/v1/workspaces/{team}/mfa-policy", new WorkspaceMfaPolicyRequest(true));
        required.StatusCode.Should().Be(HttpStatusCode.OK, await required.Content.ReadAsStringAsync(Cancellation));
    }

    // A team of the owner with the member in it, through an invitation the member accepts.
    private static async Task<WorkspaceId> TeamAsync(TestAccount owner, TestAccount member, string role = "editor")
    {
        var team = await IdentityApiHost.ReadAsync<WorkspaceResponse>(await owner.Browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Team")));
        var invitation = await IdentityApiHost.ReadAsync<InvitationResponse>(await owner.Browser.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest(member.Email, role)));
        var token = Uri.UnescapeDataString(invitation.Link!.Split("token=")[1]);
        (await member.Browser.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(token)}/accept", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        return team.Id;
    }

    private static async Task<HttpResponseMessage> KeyGetAsync(HttpClient client, string key, WorkspaceId team)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/workspaces/{team}/members");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add(PrismRag.Abstractions.Access.WorkspaceHeaders.WorkspaceId, team.ToString());
        return await client.SendAsync(request, Cancellation);
    }
}

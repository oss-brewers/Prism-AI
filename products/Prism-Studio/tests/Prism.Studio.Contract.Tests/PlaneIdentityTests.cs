using System.Net;
using System.Net.Http.Headers;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;
using static Prism.Studio.Contract.Tests.Contract;

namespace Prism.Studio.Contract.Tests;

/// <summary>T12.3, STU-PLT-9, L06, section 2.2, on HTTP: the token a component receives holds exactly the permissions mapped for that component,
/// expires within five minutes, and is refused by another component, whose audience it is not; a token that is not Studio's is refused.</summary>
[Trait("Category", "Contract")]
public sealed class PlaneIdentityTests(InProcessBinding host)
{
    private readonly HttpBinding _http = new(host);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Try(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (PlaneException exception) when (exception.Error.Code == StudioErrors.AuthComponentRefused)
        {
            // Refused by the component: the token still reached it.
        }
    }

    private string TokenOf(string pathPrefix) => _http.Calls.Last(c => c.Path.StartsWith(pathPrefix, StringComparison.Ordinal)).Token!;

    [Theory]
    [InlineData(WorkspaceRole.Admin)]
    [InlineData(WorkspaceRole.Viewer)]
    public async Task A_token_holds_exactly_the_permissions_mapped_for_its_component_and_lives_at_most_five_minutes(WorkspaceRole role)
    {
        var workspace = NewWorkspace();
        await _http.Agents.EnsureTenantAsync(Provisioning(workspace), Ct);
        var member = Member(workspace, role, ApproverGroup);
        // Whether the component grants the call is the role map's business; the token it was sent is what is checked here.
        await Try(async () => await _http.Models.GetSettingsAsync(member, Ct));
        await Try(async () => await _http.Agents.GetTenantSettingsAsync(member, Ct));
        await Try(async () => await _http.Runs.ListApprovalsAsync(member, new ApprovalQuery(), Ct));

        foreach (var (prefix, component) in new[] { ("/manage/", PermissionMap.Gateway), ("/agents-api/", PermissionMap.Agents), ("/approvals", PermissionMap.Workflow) })
        {
            var claims = HttpBinding.Claims(TokenOf(prefix));
            claims.GetProperty("aud").GetString().Should().Be(component);
            claims.GetProperty("iss").GetString().Should().Be(HttpBinding.Issuer);
            claims.GetProperty("tenant_id").GetString().Should().Be(workspace.Value);
            claims.GetProperty("sub").GetString().Should().Be("user:ana");
            claims.GetProperty("groups").EnumerateArray().Select(g => g.GetString()).Should().Equal(ApproverGroup);
            claims.GetProperty("prism_permission").EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo(PermissionMap.For(role, component),
                $"a token for {component} carries that component's permissions of the role, and no other component's");
            var lifetime = claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64();
            lifetime.Should().BeInRange(1, 300);
        }
    }

    [Fact]
    public async Task A_token_for_one_component_is_refused_by_another()
    {
        var workspace = NewWorkspace();
        var admin = Member(workspace, WorkspaceRole.Admin);
        await _http.Models.GetSettingsAsync(admin, Ct);
        var gatewayToken = TokenOf("/manage/");

        using var client = _http.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, "agents-api/tenant/settings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", gatewayToken);
        using var response = await client.SendAsync(request, Ct);
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);

        using var workflow = new HttpRequestMessage(HttpMethod.Get, "approvals");
        workflow.Headers.Authorization = new AuthenticationHeaderValue("Bearer", gatewayToken);
        using var refused = await client.SendAsync(workflow, Ct);
        refused.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_token_that_is_not_Studios_or_none_is_refused()
    {
        var workspace = NewWorkspace();
        await _http.Models.GetSettingsAsync(Member(workspace, WorkspaceRole.Admin), Ct);
        var genuine = TokenOf("/manage/");
        var parts = genuine.Split('.');
        var forged = parts[0] + "." + parts[1] + "." + parts[2][..^4] + (parts[2].EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

        using var client = _http.Client();
        foreach (var token in new string?[] { null, "not-a-token", forged })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"manage/tenants/{workspace.Value}/settings");
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await client.SendAsync(request, Ct);
            response.StatusCode.Should().BeOneOf([HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden], $"the token '{token ?? "(none)"}' is not one of Studio's");
        }
    }

    [Fact]
    public async Task A_component_refuses_a_workspace_the_token_is_not_of()
    {
        var ana = Member(NewWorkspace(), WorkspaceRole.Admin);
        var bob = Member(NewWorkspace(), WorkspaceRole.Admin);
        await _http.Models.GetSettingsAsync(ana, Ct);
        var anas = TokenOf("/manage/");
        using var client = _http.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"manage/tenants/{bob.Workspace.Value}/settings");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", anas);
        using var response = await client.SendAsync(request, Ct);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "Studio's authoriser compares the token's workspace with the one asked about");
    }
}

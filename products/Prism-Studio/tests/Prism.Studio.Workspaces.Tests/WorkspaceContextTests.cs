using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T1.4: the scope of a workspace and its principal.</summary>
public sealed class WorkspaceContextTests
{
    private static readonly WorkspaceId Acme = new("acme");
    private readonly IWorkspaceContext _context = new WorkspaceContext();

    [Fact]
    public void Without_a_scope_there_is_no_workspace_and_requiring_one_throws()
    {
        _context.Current.Should().BeNull();
        _context.Principal.Should().BeNull();
        FluentActions.Invoking(() => _context.RequireWorkspace()).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => _context.RequirePrincipal()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task A_scope_carries_the_workspace_the_principal_and_the_role_across_awaits_and_into_the_store_scope()
    {
        var principal = new Principal(Acme, "user:1", PrincipalKind.User);
        using (WorkspaceContext.Begin(principal, WorkspaceRole.Builder))
        {
            await Task.Yield();
            _context.RequireWorkspace().Should().Be(Acme);
            _context.Principal!.Subject.Should().Be(principal.Subject);
            _context.Principal.Permissions.Should().BeEquivalentTo(PermissionMap.For(WorkspaceRole.Builder));
            _context.Role.Should().Be(WorkspaceRole.Builder);
            WorkspaceScope.CurrentWorkspace.Should().Be(Acme);
        }

        _context.Current.Should().BeNull();
        WorkspaceScope.CurrentWorkspace.Should().BeNull();
    }

    [Fact]
    public void Nested_scopes_of_one_workspace_restore_the_outer_principal()
    {
        var outer = new Principal(Acme, "user:1", PrincipalKind.User);
        var inner = new Principal(Acme, "app:7", PrincipalKind.App);
        using (WorkspaceContext.Begin(outer))
        {
            using (WorkspaceContext.Begin(inner))
            {
                _context.Principal.Should().Be(inner);
            }

            _context.Principal.Should().Be(outer);
        }
    }

    [Fact]
    public void A_scope_of_another_workspace_cannot_open_inside_one()
    {
        using var acme = WorkspaceContext.Begin(new Principal(Acme, "u", PrincipalKind.User));
        FluentActions.Invoking(() => WorkspaceContext.Begin(new Principal(new WorkspaceId("globex"), "u", PrincipalKind.User))).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Scopes_close_in_reverse_order_and_closing_twice_is_harmless()
    {
        var outer = WorkspaceContext.Begin(new Principal(Acme, "u", PrincipalKind.User));
        var inner = WorkspaceContext.Begin(new Principal(Acme, "v", PrincipalKind.User));
        FluentActions.Invoking(outer.Dispose).Should().Throw<InvalidOperationException>();
        inner.Dispose();
        inner.Dispose();
        outer.Dispose();
    }

    [Fact]
    public void The_current_span_carries_the_tenant()
    {
        using var listener = new ActivityListener { ShouldListenTo = _ => true, Sample = (ref _) => ActivitySamplingResult.AllData };
        ActivitySource.AddActivityListener(listener);
        using var source = new ActivitySource("test");
        using var activity = source.StartActivity("request")!;
        using (WorkspaceContext.Begin(new Principal(Acme, "u", PrincipalKind.User)))
        {
            activity.GetTagItem(WorkspaceContext.TenantAttribute).Should().Be("acme");
        }
    }
}

/// <summary>T1.4, STU-WSP-9: single tenancy, and its refusal on a public address without the confirmation.</summary>
public sealed class SingleWorkspaceTests
{
    private static IConfiguration Config(params (string, string)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Item1, v.Item2))).Build();

    [Fact]
    public void Multi_is_the_default()
    {
        var (options, problems) = StudioTenancyOptions.Read(Config(), ["http://0.0.0.0:8080"]);
        options.Mode.Should().Be(TenancyMode.Multi);
        problems.Should().BeEmpty();
    }

    [Fact]
    public void Single_mode_needs_its_workspace() =>
        StudioTenancyOptions.Read(Config(("Prism:Studio:Tenancy:Mode", "Single")), ["http://localhost:5000"]).Problems
            .Should().ContainSingle().Which.Should().Contain("Prism:Studio:Tenancy:SingleWorkspace");

    [Theory]
    [InlineData("http://localhost:5000")]
    [InlineData("http://127.0.0.1:8080")]
    [InlineData("http://[::1]:8080")]
    public void Single_mode_on_a_loopback_address_is_accepted(string address)
    {
        var (options, problems) = StudioTenancyOptions.Read(Config(("Prism:Studio:Tenancy:Mode", "Single"), ("Prism:Studio:Tenancy:SingleWorkspace", "eval")), [address]);
        problems.Should().BeEmpty();
        options.SingleWorkspace.Should().Be(new WorkspaceId("eval"));
    }

    [Theory]
    [InlineData("http://0.0.0.0:8080")]
    [InlineData("http://*:8080")]
    [InlineData("http://+:80")]
    [InlineData("https://studio.example")]
    public void Single_mode_on_a_public_address_is_refused_without_the_confirmation(string address)
    {
        var settings = new[] { ("Prism:Studio:Tenancy:Mode", "Single"), ("Prism:Studio:Tenancy:SingleWorkspace", "eval") };
        StudioTenancyOptions.Read(Config(settings), [address]).Problems.Should().ContainSingle().Which.Should().Contain("AllowSingleOutsideLoopback");
        StudioTenancyOptions.Read(Config([.. settings, ("Prism:Studio:Tenancy:AllowSingleOutsideLoopback", "true")]), [address]).Problems.Should().BeEmpty();
    }

    [Fact]
    public void A_wrong_mode_or_slug_is_named()
    {
        StudioTenancyOptions.Read(Config(("Prism:Studio:Tenancy:Mode", "Solo")), []).Problems.Should().ContainSingle().Which.Should().Contain("Prism:Studio:Tenancy:Mode");
        StudioTenancyOptions.Read(Config(("Prism:Studio:Tenancy:Mode", "Single"), ("Prism:Studio:Tenancy:SingleWorkspace", "default")), []).Problems
            .Should().ContainSingle().Which.Should().Contain("not a workspace identifier");
    }

    private static async Task<(int Status, Principal? Seen, WorkspaceRole? Role)> SendAsync(StudioTenancyOptions tenancy, string path)
    {
        Principal? seen = null;
        WorkspaceRole? role = null;
        var context = new WorkspaceContext();
        var middleware = new WorkspaceRequestMiddleware(_ => { seen = context.Principal; role = context.Role; return Task.CompletedTask; }, tenancy);
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        http.Response.Body = new MemoryStream();
        await middleware.InvokeAsync(http);
        return (http.Response.StatusCode, seen, role);
    }

    private static readonly StudioTenancyOptions Single = new() { Mode = TenancyMode.Single, SingleWorkspace = new WorkspaceId("eval") };

    [Fact]
    public async Task In_single_mode_every_request_is_the_owner_of_the_one_workspace()
    {
        var (status, seen, role) = await SendAsync(Single, "/api/v1/workspaces/eval/solutions");
        status.Should().Be(200);
        seen!.Workspace.Should().Be(new WorkspaceId("eval"));
        seen.Subject.Should().Be(StudioTenancyOptions.ImplicitOwner);
        role.Should().Be(WorkspaceRole.Owner);
    }

    [Theory]
    [InlineData("/api/v1/workspaces/other/solutions")]
    [InlineData("/api/v1/workspaces/Not_A_Slug/solutions")]
    public async Task Another_workspace_is_not_found(string path) => (await SendAsync(Single, path)).Status.Should().Be(404);

    [Fact]
    public async Task A_route_outside_the_workspaces_is_passed_through_without_a_scope()
    {
        var (status, seen, _) = await SendAsync(Single, "/health/ready");
        status.Should().Be(200);
        seen.Should().BeNull();
    }

    [Fact]
    public async Task In_multi_mode_before_sign_in_exists_a_workspace_route_is_unauthenticated() =>
        (await SendAsync(new StudioTenancyOptions(), "/api/v1/workspaces/acme/solutions")).Status.Should().Be(401);
}

public sealed class RolePermissionTests
{
    [Fact]
    public void A_user_principal_opened_with_a_role_takes_the_roles_permissions()
    {
        var context = new WorkspaceContext();
        using (WorkspaceContext.Begin(new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User), WorkspaceRole.Viewer))
        {
            context.Principal!.Permissions.Should().BeEquivalentTo(PermissionMap.For(WorkspaceRole.Viewer));
        }

        using (WorkspaceContext.Begin(new Principal(new WorkspaceId("acme"), "app:1", PrincipalKind.App), WorkspaceRole.Owner))
        {
            context.Principal!.Permissions.Should().BeEmpty("an app's permissions are its own (L07, section 8), never a role's");
        }
    }
}

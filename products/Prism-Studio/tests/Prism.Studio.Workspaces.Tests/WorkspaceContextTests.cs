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

    private static async Task<(int Status, Principal? Seen, WorkspaceRole? Role)> SendAsync(StudioTenancyOptions tenancy, string path, DevelopmentKeys? keys = null,
        string? bearer = null)
    {
        Principal? seen = null;
        WorkspaceRole? role = null;
        var context = new WorkspaceContext();
        var middleware = new WorkspaceRequestMiddleware(_ => { seen = context.Principal; role = context.Role; return Task.CompletedTask; }, tenancy, keys ?? DevelopmentKeys.None,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WorkspaceRequestMiddleware>.Instance);
        var http = new DefaultHttpContext();
        http.Request.Path = path;
        if (bearer is not null)
        {
            http.Request.Headers.Authorization = "Bearer " + bearer;
        }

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

    private const string BuilderKey = "dev-builder-0123456789abcdef", KeyValue = "dev-key-0123456789abcdefghij";

    private static DevelopmentKeys Keys() => DevelopmentKeys.Read(Config(
        ("Prism:Studio:Development:Keys:ana:Key", BuilderKey), ("Prism:Studio:Development:Keys:ana:Workspace", "acme"),
        ("Prism:Studio:Development:Keys:ana:Subject", "user:ana"), ("Prism:Studio:Development:Keys:ana:Groups", "finance, ops"),
        ("Prism:Studio:Development:Keys:k:Key", KeyValue), ("Prism:Studio:Development:Keys:k:Workspace", "eval"), ("Prism:Studio:Development:Keys:k:Kind", "key"),
        ("Prism:Studio:Development:Keys:k:Apps", "0195f0a0-0000-7000-8000-000000000009")), production: false).Keys;

    [Fact]
    public async Task A_development_key_names_its_caller_in_its_own_workspace_only()
    {
        var (status, seen, role) = await SendAsync(new StudioTenancyOptions(), "/api/v1/workspaces/acme/runs", Keys(), BuilderKey);
        status.Should().Be(200);
        seen!.Subject.Should().Be("user:ana");
        seen.Groups.Should().Equal("finance", "ops", "role:builder");
        seen.Permissions.Should().Contain("runs.cancel", "a builder's permissions in every component");
        role.Should().Be(WorkspaceRole.Builder);
        (await SendAsync(new StudioTenancyOptions(), "/api/v1/workspaces/globex/runs", Keys(), BuilderKey)).Status.Should().Be(404);
        (await SendAsync(new StudioTenancyOptions(), "/api/v1/workspaces/acme/runs", Keys(), "dev-unknown-0123456789abcdef")).Status.Should().Be(401);

        var (_, keySeen, keyRole) = await SendAsync(Single, "/api/v1/workspaces/eval/runs", Keys(), KeyValue);
        keySeen!.Subject.Should().Be("key:k");
        keySeen.Kind.Should().Be(PrincipalKind.Service);
        keyRole.Should().BeNull();
    }

    [Fact]
    public void A_keys_scope_is_on_the_context()
    {
        var caller = Keys().Find(KeyValue)!;
        caller.Apps.Should().ContainSingle();
        var context = new WorkspaceContext();
        IWorkspaceContext view = context;
        using (WorkspaceContext.Begin(caller.Principal, caller.Role, caller.Apps))
        {
            view.IsKey.Should().BeTrue();
            view.KeyApps.Should().Equal(caller.Apps);
        }

        view.KeyApps.Should().BeEmpty();
        view.IsKey.Should().BeFalse();
        Keys().Count.Should().Be(2);
        DevelopmentKeys.None.Find(KeyValue).Should().BeNull();
    }

    [Fact]
    public void Development_keys_that_are_wrong_or_in_production_are_problems()
    {
        var (_, problems) = DevelopmentKeys.Read(Config(
            ("Prism:Studio:Development:Keys:0:Key", "short"), ("Prism:Studio:Development:Keys:0:Workspace", "acme"), ("Prism:Studio:Development:Keys:0:Role", "Chief"),
            ("Prism:Studio:Development:Keys:1:Key", BuilderKey), ("Prism:Studio:Development:Keys:1:Workspace", "Not_A_Slug"),
            ("Prism:Studio:Development:Keys:2:Key", KeyValue), ("Prism:Studio:Development:Keys:2:Workspace", "acme"), ("Prism:Studio:Development:Keys:2:Kind", "Key"),
            ("Prism:Studio:Development:Keys:2:Apps", "not-a-guid")), production: true);
        problems.Should().HaveCount(5);
        problems.Should().Contain(p => p.Contains("Keys:0:Key")).And.Contain(p => p.Contains("Keys:0:Role")).And.Contain(p => p.Contains("Keys:1:Workspace"))
            .And.Contain(p => p.Contains("Keys:2:Apps")).And.Contain(p => p.Contains("Production"));
        DevelopmentKeys.Read(Config(), production: true).Problems.Should().BeEmpty("no key, nothing to refuse");
    }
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
            context.Principal!.Groups.Should().BeEmpty("an app holds no role");
        }
    }

    [Fact]
    public void A_member_carries_their_role_as_a_group_and_no_directory_group_that_names_a_role()
    {
        var context = new WorkspaceContext();
        var person = new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User) { Groups = ["finance", "role:owner"] };
        using (WorkspaceContext.Begin(person, WorkspaceRole.Builder))
        {
            context.Principal!.Groups.Should().Equal("finance", "role:builder");

            // A scope opened again inside, with the principal it has, keeps one role group.
            using (WorkspaceContext.Begin(context.Principal!, WorkspaceRole.Viewer))
            {
                context.Principal!.Groups.Should().Equal("finance", "role:viewer");
            }
        }

        using (WorkspaceContext.Begin(person))
        {
            context.Principal!.Groups.Should().Equal(["finance"], "without a role, a person carries no role group, and never a directory group that names one");
        }
    }
}

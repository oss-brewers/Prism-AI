using PrismRag.Abstractions.Access;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Infrastructure.Tests.Tenancy;

[Trait("Category", "Unit")]
public sealed class WorkspaceResolutionMiddlewareTests
{
    private readonly TenantId _workspace = TenantId.New();
    private readonly string _user = TestSubjects.New();
    private readonly WorkspaceResolutionMiddleware _middleware = new();

    [Fact]
    public async Task Request__names_no_workspace__runs_without_a_scope()
    {
        var context = Request(user: null, header: null);
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Ran.Should().BeTrue();
        seen.Workspace.Should().BeNull();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task Header__member__opens_the_scope_with_the_role_for_the_rest_of_the_pipeline()
    {
        var context = Request(SignedIn(), _workspace.ToString(), membership: new Membership(WorkspaceRole.Editor));
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().Be(_workspace);
        seen.User.Should().Be(_user);
        seen.Role.Should().Be(WorkspaceRole.Editor);
        WorkspaceScope.CurrentWorkspace.Should().BeNull("the scope closes with the request");
    }

    [Fact]
    public async Task Header__not_a_tenant_id__is_400()
    {
        var context = Request(SignedIn(), "not an id!");

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status400BadRequest, WorkspaceResolutionCodes.Invalid);
    }

    [Fact]
    public async Task Header__nobody_signed_in__is_401()
    {
        var context = Request(user: null, _workspace.ToString());

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status401Unauthorized, WorkspaceResolutionCodes.Unauthenticated);
    }

    [Fact]
    public async Task Header__not_a_member__is_404_so_that_the_workspace_is_not_revealed()
    {
        var context = Request(SignedIn(), _workspace.ToString(), membership: new Membership(null));

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status404NotFound, WorkspaceResolutionCodes.NotMember);
    }

    [Fact]
    public async Task Header__no_membership_lookup__is_404()
    {
        var context = Request(SignedIn(), _workspace.ToString());

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status404NotFound, WorkspaceResolutionCodes.NotMember);
    }

    [Fact]
    public async Task No_header__a_signed_in_user__acts_in_the_personal_workspace()
    {
        var context = Request(SignedIn(), header: null, membership: new Membership(WorkspaceRole.Owner, personal: _workspace));
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().Be(_workspace);
        seen.User.Should().Be(_user);
        seen.Role.Should().Be(WorkspaceRole.Owner);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task No_header__without_a_lookup_a_personal_workspace_or_its_membership__runs_without_a_scope(bool lookup, bool personal)
    {
        IWorkspaceMembership? membership = lookup ? new Membership(null, personal ? _workspace : null) : null;
        var context = Request(SignedIn(), header: null, membership: membership);
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Ran.Should().BeTrue();
        seen.Workspace.Should().BeNull();
    }

    [Fact]
    public async Task No_header__a_principal_without_a_subject__runs_without_a_scope()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "no subject")], authenticationType: "test"));
        var context = Request(principal, header: null, membership: new Membership(WorkspaceRole.Owner, personal: _workspace));
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().BeNull();
    }

    [Fact]
    public async Task Credential_bound_to_a_workspace__opens_its_scope_with_the_granted_role()
    {
        var context = Request(SignedIn(bound: _workspace, role: "admin"), header: null);
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().Be(_workspace);
        seen.Role.Should().Be(WorkspaceRole.Admin);
    }

    [Fact]
    public async Task Credential_bound_to_a_workspace__and_the_same_header__is_accepted()
    {
        var context = Request(SignedIn(bound: _workspace, role: null), _workspace.ToString());
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().Be(_workspace);
        seen.Role.Should().BeNull();
    }

    [Fact]
    public async Task Credential_bound_to_a_workspace__and_another_in_the_header__is_403()
    {
        var context = Request(SignedIn(bound: _workspace, role: "owner"), TenantId.New().ToString());

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status403Forbidden, WorkspaceResolutionCodes.Mismatch);
    }

    [Fact]
    public async Task Credential_bound_to_a_workspace_without_a_user__opens_its_scope_without_one()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PrismRagClaimTypes.Workspace, _workspace.ToString())], authenticationType: "embed"));
        var context = Request(principal, header: null);
        var seen = Observe(out var next);

        await _middleware.InvokeAsync(context, next);

        seen.Workspace.Should().Be(_workspace);
        seen.User.Should().BeNull();
    }

    [Fact]
    public async Task Credential_naming_no_valid_workspace__without_a_header__is_401()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PrismRagClaimTypes.Workspace, "not a workspace!")], authenticationType: "embed"));
        var context = Request(principal, header: null);

        await _middleware.InvokeAsync(context, Unreachable);

        await ShouldBeProblemAsync(context, StatusCodes.Status401Unauthorized, WorkspaceResolutionCodes.Unauthenticated);
    }

    [Fact]
    public async Task Refusal__without_a_problem_service__still_sets_the_status()
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().BuildServiceProvider() };
        context.Request.Headers[WorkspaceHeaders.TenantId] = "not an id!";

        await _middleware.InvokeAsync(context, Unreachable);

        context.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
    }

    [Fact]
    public void Registration__adds_the_middleware_and_the_context()
    {
        using var provider = new ServiceCollection().AddLogging().AddPrismRagTenancy().BuildServiceProvider();

        provider.GetRequiredService<WorkspaceResolutionMiddleware>().Should().NotBeNull();
        provider.GetRequiredService<IWorkspaceContext>().Should().BeOfType<WorkspaceContext>();
        provider.GetRequiredService<SystemScope>().Should().NotBeNull();
    }

    private static Task Unreachable(HttpContext context) => throw new InvalidOperationException("The pipeline must not continue.");

    private static Observation Observe(out RequestDelegate next)
    {
        var seen = new Observation();
        next = _ =>
        {
            seen.Ran = true;
            seen.Workspace = WorkspaceScope.CurrentWorkspace;
            seen.User = WorkspaceScope.CurrentUser;
            seen.Role = WorkspaceScope.CurrentRole;
            return Task.CompletedTask;
        };
        return seen;
    }

    private ClaimsPrincipal SignedIn(TenantId? bound = null, string? role = null)
    {
        var claims = new List<Claim> { new(PrismRagClaimTypes.Subject, _user.ToString()) };
        if (bound is { } workspace)
        {
            claims.Add(new Claim(PrismRagClaimTypes.Workspace, workspace.ToString()));
        }

        if (role is not null)
        {
            claims.Add(new Claim(PrismRagClaimTypes.WorkspaceRole, role));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "test"));
    }

    private static DefaultHttpContext Request(ClaimsPrincipal? user, string? header, IWorkspaceMembership? membership = null)
    {
        var services = new ServiceCollection().AddLogging().AddProblemDetails();
        if (membership is not null)
        {
            services.AddSingleton(membership);
            if (membership is IMembershipLookup lookup)
            {
                services.AddSingleton(lookup);
            }
        }

        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        context.Response.Body = new MemoryStream();
        if (user is not null)
        {
            context.User = user;
        }

        if (header is not null)
        {
            context.Request.Headers[WorkspaceHeaders.TenantId] = header;
        }

        return context;
    }

    private static async Task ShouldBeProblemAsync(HttpContext context, int status, string code)
    {
        context.Response.StatusCode.Should().Be(status);
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body, cancellationToken: TestContext.Current.CancellationToken);
        document.RootElement.GetProperty("code").GetString().Should().Be(code);
        document.RootElement.GetProperty("status").GetInt32().Should().Be(status);
    }

    private sealed class Observation
    {
        public bool Ran { get; set; }

        public TenantId? Workspace { get; set; }

        public string? User { get; set; }

        public WorkspaceRole? Role { get; set; }
    }

    private sealed class Membership(WorkspaceRole? role, TenantId? personal = null) : IMembershipLookup
    {
        public Task<WorkspaceRole?> RoleOfAsync(string user, TenantId workspace, CancellationToken cancellationToken) => Task.FromResult(role);

        public Task<TenantId?> PersonalWorkspaceOfAsync(string user, CancellationToken cancellationToken) => Task.FromResult(personal);
    }
}

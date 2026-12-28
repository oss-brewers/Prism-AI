using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Api;

[Trait("Category", "Unit")]
public sealed class EndpointSecurityTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rule__finds_an_api_route_that_declares_nothing__and_ignores_the_rest()
    {
        await using var app = await StartAsync(PermissionDecision.Allow, map: endpoints =>
        {
            endpoints.MapGet("/api/v1/forgotten", () => "nothing declared");
            endpoints.MapGet("/health/probe", () => "not an API route");
        });

        var undeclared = EndpointSecurityMetadata.Undeclared(((IEndpointRouteBuilder)app).DataSources);
        var described = EndpointSecurityMetadata.Describe(((IEndpointRouteBuilder)app).DataSources);

        undeclared.Should().ContainSingle().Which.Should().Contain("GET /api/v1/forgotten");
        described.Select(route => route.Pattern).Should().NotContain("/health/probe");
        described.Single(route => route.Pattern == "/api/v1/open").Security.Should().BeOfType<AnonymousEndpoint>().Which.Reason.Should().Be("open to all");
        described.Single(route => route.Pattern == "/api/v1/mine").Security.Should().BeOfType<SignedInEndpoint>();
        described.Single(route => route.Pattern == "/api/v1/workspaces/{workspaceId}/thing").Security.Should().Be(new PermissionEndpoint(Permission.ManageMembers, "admin", ResourceRef.WorkspaceKind));
    }

    [Fact]
    public async Task Rule__finds_a_route_of_the_rest_api_under_rag_that_declares_nothing()
    {
        await using var app = await StartAsync(PermissionDecision.Allow, map: endpoints => endpoints.MapGet("/rag/v1/forgotten", () => "nothing declared"));

        EndpointSecurityMetadata.Undeclared(((IEndpointRouteBuilder)app).DataSources).Should().ContainSingle().Which.Should().Contain("GET /rag/v1/forgotten");
    }

    [Theory]
    [InlineData(PermissionDecision.Allow, HttpStatusCode.OK, null)]
    [InlineData(PermissionDecision.DenyForbidden, HttpStatusCode.Forbidden, PermissionErrorCodes.Forbidden)]
    [InlineData(PermissionDecision.DenyNotFound, HttpStatusCode.NotFound, PermissionErrorCodes.NotFound)]
    public async Task Filter__runs_the_handler_only_when_the_service_allows(PermissionDecision decision, HttpStatusCode status, string? code)
    {
        await using var app = await StartAsync(decision);

        var response = await app.GetTestClient().GetAsync(new Uri($"/api/v1/workspaces/{TenantId.New()}/thing", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await CodeOfAsync(response)).Should().Be(code);
        }
    }

    [Fact]
    public async Task Filter__asks_about_the_workspace_the_route_names()
    {
        var service = new Decisions(PermissionDecision.Allow);
        await using var app = await StartAsync(service);
        var workspace = TenantId.New();

        await app.GetTestClient().GetAsync(new Uri($"/api/v1/workspaces/{workspace}/thing", UriKind.Relative), Cancellation);

        service.Asked.Should().ContainSingle().Which.Should().Be((Permission.ManageMembers, ResourceRef.ForWorkspace(workspace), "admin"));
    }

    [Fact]
    public async Task Filter__a_malformed_workspace_in_the_route__is_a_404_without_asking()
    {
        var service = new Decisions(PermissionDecision.Allow);
        await using var app = await StartAsync(service);

        var response = await app.GetTestClient().GetAsync(new Uri("/api/v1/workspaces/not%20an%20id!/thing", UriKind.Relative), Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        service.Asked.Should().BeEmpty();
    }

    [Fact]
    public async Task Resolver__without_a_route_value__takes_the_workspace_the_request_acts_in__or_none()
    {
        var resolver = new WorkspaceResourceResolver();
        var workspace = TenantId.New();
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddPrismRagTenancy().AddLogging().BuildServiceProvider() };

        var none = await resolver.ResolveAsync(context, Cancellation);
        ResourceRef? acting;
        using (WorkspaceScope.Begin(workspace))
        {
            acting = await resolver.ResolveAsync(context, Cancellation);
        }

        none.Should().BeNull();
        acting.Should().Be(ResourceRef.ForWorkspace(workspace));
        resolver.Kind.Should().Be(ResourceRef.WorkspaceKind);
    }

    [Fact]
    public async Task Filter__without_a_resolver_for_the_kind__fails_loudly()
    {
        await using var app = await StartAsync(PermissionDecision.Allow, map: endpoints =>
            endpoints.MapGet("/api/v1/datasets/{id}", () => "dataset").RequirePermission(Permission.Read, "datasets:read", "dataset"));

        var act = () => app.GetTestClient().GetAsync(new Uri("/api/v1/datasets/d1", UriKind.Relative), Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*resource kind 'dataset'*");
    }

    [Fact]
    public void Declarations__need_a_reason()
    {
        var builder = WebApplication.CreateBuilder();
        var app = builder.Build();

        var anonymous = () => app.MapGet("/api/v1/x", () => "x").AllowAnonymousBecause(" ");
        var signedIn = () => app.MapGet("/api/v1/y", () => "y").RequireSignedIn("");
        var permission = () => app.MapGet("/api/v1/z", () => "z").RequirePermission(Permission.Read, resourceKind: "");

        anonymous.Should().Throw<ArgumentException>();
        signedIn.Should().Throw<ArgumentException>();
        permission.Should().Throw<ArgumentException>();
    }

    private static Task<WebApplication> StartAsync(PermissionDecision decision, Action<WebApplication>? map = null) => StartAsync(new Decisions(decision), map);

    private static async Task<WebApplication> StartAsync(Decisions service, Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagEndpointSecurity();
        builder.Services.AddSingleton<IKnowledgeAuthorizer>(service);
        builder.Services.AddAuthentication("test").AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, AlwaysSignedIn>("test", null);
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/api/v1/open", () => "open").AllowAnonymousBecause("open to all");
        app.MapGet("/api/v1/mine", () => "mine").RequireSignedIn("the caller's own");
        app.MapGet("/api/v1/workspaces/{workspaceId}/thing", () => "thing").RequirePermission(Permission.ManageMembers, "admin");
        map?.Invoke(app);
        await app.StartAsync(Cancellation);
        return app;
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation)).GetProperty("code").GetString();

    private sealed class Decisions(PermissionDecision decision) : IKnowledgeAuthorizer
    {
        public List<(Permission, ResourceRef, string?)> Asked { get; } = [];

        public ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken)
        {
            Asked.Add((permission, resource, scope));
            return ValueTask.FromResult(decision);
        }

        public ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => ValueTask.FromResult(decision == PermissionDecision.Allow);

        public ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) => ValueTask.FromResult(Result.Success());

        public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
            where T : class, IShareable => source;

        public ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, System.Linq.Expressions.Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
            where T : class, IShareable => ValueTask.FromResult(source);
    }

    private sealed class AlwaysSignedIn(
        Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder) : Microsoft.AspNetCore.Authentication.AuthenticationHandler<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.Success(new Microsoft.AspNetCore.Authentication.AuthenticationTicket(
                new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("sub", "someone")], "test")), "test")));
    }
}

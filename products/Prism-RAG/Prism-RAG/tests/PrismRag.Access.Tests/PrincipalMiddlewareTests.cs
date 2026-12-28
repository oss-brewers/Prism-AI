using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Contracts;
using PrismRag.Access.Infrastructure;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Access.Tests;

/// <summary>
/// The principal middleware (L09, section 1; C3.4): a credential that names no tenant or no subject is refused, a suspended
/// tenant is refused, and a caller without a credential passes to the routes open to anyone.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PrincipalMiddlewareTests
{
    private readonly string _user = TestSubjects.New();
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task A_caller_without_a_credential__passes()
    {
        var (status, passed, _) = await RunAsync(new ClaimsPrincipal(new ClaimsIdentity()));

        (status, passed).Should().Be((StatusCodes.Status200OK, true));
    }

    [Fact]
    public async Task A_token_without_a_tenant__is_refused()
    {
        var (status, passed, code) = await RunAsync(Principal(tenant: null, user: _user.ToString()));

        (status, passed, code).Should().Be((StatusCodes.Status401Unauthorized, false, AccessErrorCodes.TenantMissing));
    }

    [Fact]
    public async Task A_token_without_a_subject__is_refused()
    {
        var (status, passed, code) = await RunAsync(Principal(_tenant.ToString(), user: null));

        (status, passed, code).Should().Be((StatusCodes.Status401Unauthorized, false, AccessErrorCodes.SubjectMissing));
    }

    [Fact]
    public async Task A_suspended_tenant__is_refused_with_403__an_erasing_one_with_410__and_an_active_one_passes()
    {
        var suspended = await RunAsync(Principal(_tenant.ToString(), _user.ToString()), new Tenants(TenantLifecycleState.Suspended));
        var erasing = await RunAsync(Principal(_tenant.ToString(), _user.ToString()), new Tenants(TenantLifecycleState.Erasing));
        var active = await RunAsync(Principal(_tenant.ToString(), _user.ToString()), new Tenants(TenantLifecycleState.Active));

        (suspended.Status, suspended.Passed, suspended.Code).Should().Be((StatusCodes.Status403Forbidden, false, AccessErrorCodes.TenantSuspended));
        (erasing.Status, erasing.Passed, erasing.Code).Should().Be((StatusCodes.Status410Gone, false, AccessErrorCodes.TenantErasing));
        (active.Status, active.Passed).Should().Be((StatusCodes.Status200OK, true));
    }

    [Fact]
    public async Task A_token__maps_its_claims_to_the_platforms__and_a_tenant_that_is_not_valid_is_left_out()
    {
        var names = new AccessClaimNames();
        var group = IdFactory.System.NewGuid();
        var token = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tenant_id", _tenant.Value.ToString()), new Claim("sub", _user.ToString()), new Claim("prism_role", "editor"), new Claim("groups", group.ToString()), new Claim("prism_platform_admin", "true")], "jwt"));
        var odd = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "not a tenant!"), new Claim("sub", "someone")], "jwt"));

        var mapped = TokenClaims.Map(token, new AccessOptions(), names, "Token:test");
        var refused = TokenClaims.Map(odd, new AccessOptions(), names, "Token:test");

        mapped.FindFirstValue(PrismRagClaimTypes.Workspace).Should().Be(_tenant.ToString());
        mapped.FindFirstValue(PrismRagClaimTypes.Subject).Should().Be(_user.ToString());
        mapped.FindFirstValue(PrismRagClaimTypes.WorkspaceRole).Should().Be("editor");
        mapped.FindFirstValue(PrismRagClaimTypes.PlatformAdmin).Should().Be("true");
        mapped.FindFirstValue(PrismRagClaimTypes.Credential).Should().Be(CredentialKinds.Token);
        mapped.FindFirstValue(PrismRagClaimTypes.Group).Should().Be(group.ToString());
        refused.FindFirstValue(PrismRagClaimTypes.Workspace).Should().BeNull("a tenant claim that is not a valid tenant is left out");
        TokenClaims.Map(new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "acme")], "jwt")), new AccessOptions(), names, "Token:test")
            .FindFirstValue(PrismRagClaimTypes.Workspace).Should().Be("acme", "from C6.1 a tenant is any valid string");
        refused.FindFirstValue(PrismRagClaimTypes.Subject).Should().Be("someone", "from C6.2 a subject is any string of up to 200 characters");
        TokenClaims.Map(new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", new string('s', Subjects.MaximumLength + 1))], "jwt")), new AccessOptions(), names, "Token:test")
            .FindFirstValue(PrismRagClaimTypes.Subject).Should().BeNull("a subject of more than 200 characters is not one");
    }

    private static ClaimsPrincipal Principal(string? tenant, string? user) =>
        new(new ClaimsIdentity(
            [
                new Claim(PrismRagClaimTypes.Credential, CredentialKinds.Token),
                .. tenant is null ? Array.Empty<Claim>() : [new Claim(PrismRagClaimTypes.Workspace, tenant)],
                .. user is null ? Array.Empty<Claim>() : [new Claim(PrismRagClaimTypes.Subject, user)],
            ],
            "test"));

    private static async Task<(int Status, bool Passed, string? Code)> RunAsync(ClaimsPrincipal user, ITenantDirectory? tenants = null)
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.AddLogging();
        services.AddProblemDetails();
        if (tenants is not null)
        {
            services.AddSingleton(tenants);
        }

        await using var provider = services.BuildServiceProvider();
        var context = new DefaultHttpContext { User = user, RequestServices = provider };
        context.Response.Body = new MemoryStream();
        var passed = false;
        await new PrincipalMiddleware(new AccessOptions(), new KnownTenants(TimeProvider.System)).InvokeAsync(context, _ =>
        {
            passed = true;
            return Task.CompletedTask;
        });

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        var code = body.Length == 0 ? null : JsonElement.Parse(body).TryGetProperty("code", out var value) ? value.GetString() : null;
        return (context.Response.StatusCode, passed, code);
    }

    private sealed class Tenants(TenantLifecycleState state) : ITenantDirectory
    {
        public Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<TenantId>>([]);

        public Task<bool> IsActiveAsync(TenantId tenant, CancellationToken cancellationToken) => Task.FromResult(state == TenantLifecycleState.Active);

        public Task<TenantLifecycleState> StateAsync(TenantId tenant, CancellationToken cancellationToken) => Task.FromResult(state);
    }
}

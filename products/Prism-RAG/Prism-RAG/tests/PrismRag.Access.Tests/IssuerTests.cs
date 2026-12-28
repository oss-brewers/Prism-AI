using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Infrastructure;

namespace PrismRag.Access.Tests;

/// <summary>
/// Several issuers (L09, section 1; C6.2): the tokens of each configured issuer are accepted, with that issuer's claim
/// names; a token of an issuer that is not configured, or for another audience, is refused; a subject and a tenant that
/// Prism-RAG has never seen are enough to act.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IssuerTests : IAsyncLifetime
{
    private static readonly SymmetricSecurityKey _studio = new(Encoding.UTF8.GetBytes("the signing key of the first issuer of these tests, long enough"));
    private static readonly SymmetricSecurityKey _organisation = new(Encoding.UTF8.GetBytes("the signing key of the second issuer of these tests, long enough"));
    private static readonly SymmetricSecurityKey _stranger = new(Encoding.UTF8.GetBytes("the signing key of an issuer nobody configured, long enough too"));

    private WebApplication _app = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Access:Issuers:0:Name"] = "studio",
            ["Prism:Rag:Access:Issuers:0:Issuer"] = "https://studio.example.test",
            ["Prism:Rag:Access:Issuers:0:SigningKey"] = Convert.ToBase64String(_studio.Key),
            ["Prism:Rag:Access:Issuers:0:RequireHttpsMetadata"] = "false",
            ["Prism:Rag:Access:Issuers:1:Name"] = "organisation",
            ["Prism:Rag:Access:Issuers:1:Issuer"] = "https://login.organisation.test",
            ["Prism:Rag:Access:Issuers:1:Audience"] = "api://knowledge",
            ["Prism:Rag:Access:Issuers:1:SigningKey"] = Convert.ToBase64String(_organisation.Key),
            ["Prism:Rag:Access:Issuers:1:RequireHttpsMetadata"] = "false",
            ["Prism:Rag:Access:Issuers:1:Claims:Tenant"] = "tid",
            ["Prism:Rag:Access:Issuers:1:Claims:Subject"] = "oid",
            ["Prism:Rag:Access:Issuers:1:Claims:Roles"] = "app_roles",
            ["Prism:Rag:Access:RoleMap:Knowledge.Reader:0"] = "knowledge.read_all",
        });
        builder.Services.AddAccessModule(builder.Configuration, builder.Environment);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAccessPrincipal();
        _app.MapGet("/me", () => KnowledgeScope.Current is { } principal
            ? Results.Ok(new Caller(principal.Tenant.Value, principal.Subject, principal.Kind.ToWireName(), [.. principal.Permissions.Order(StringComparer.Ordinal)]))
            : Results.Unauthorized());
        await _app.StartAsync(Cancellation);
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    [Fact]
    public async Task Tokens_of_two_configured_issuers__are_accepted__each_with_its_own_claim_names()
    {
        var (studioStatus, studio) = await CallAsync(Token(_studio, "https://studio.example.test", "prism-rag", new() { ["tenant_id"] = "acme", ["sub"] = "dana@example.org", ["prism_permission"] = "rag.knowledge.read" }));
        var (organisationStatus, organisation) = await CallAsync(Token(_organisation, "https://login.organisation.test", "api://knowledge", new() { ["tid"] = "northwind", ["oid"] = "7f3c-app", ["app_roles"] = "Knowledge.Reader", ["prism_principal_kind"] = "app" }));

        studioStatus.Should().Be(HttpStatusCode.OK);
        studio.Should().BeEquivalentTo(new Caller("acme", "dana@example.org", "user", [RagPermissions.KnowledgeRead]), "a tenant and a subject Prism-RAG has never seen are enough");
        organisationStatus.Should().Be(HttpStatusCode.OK);
        organisation.Should().BeEquivalentTo(new Caller("northwind", "7f3c-app", "app", [RagPermissions.KnowledgeRead]), "the second issuer's claims are read by its own names, and its role by the role map");
    }

    [Fact]
    public async Task A_token_of_a_third_issuer__is_refused()
    {
        var (status, _) = await CallAsync(Token(_stranger, "https://elsewhere.example.test", "prism-rag", new() { ["tenant_id"] = "acme", ["sub"] = "mallory" }));
        var (forged, _) = await CallAsync(Token(_stranger, "https://studio.example.test", "prism-rag", new() { ["tenant_id"] = "acme", ["sub"] = "mallory" }));

        status.Should().Be(HttpStatusCode.Unauthorized);
        forged.Should().Be(HttpStatusCode.Unauthorized, "a configured issuer's name with another key's signature is not that issuer's token");
    }

    [Fact]
    public async Task A_token_for_another_audience__is_refused()
    {
        var (status, _) = await CallAsync(Token(_studio, "https://studio.example.test", "api://something-else", new() { ["tenant_id"] = "acme", ["sub"] = "dana@example.org" }));
        var (organisation, _) = await CallAsync(Token(_organisation, "https://login.organisation.test", "prism-rag", new() { ["tid"] = "acme", ["oid"] = "dana" }));

        status.Should().Be(HttpStatusCode.Unauthorized);
        organisation.Should().Be(HttpStatusCode.Unauthorized, "each issuer has its own audience");
    }

    [Fact]
    public async Task The_claim_names__are_configurable__and_a_token_with_the_shared_names_misses_the_issuers_own()
    {
        var (status, _) = await CallAsync(Token(_organisation, "https://login.organisation.test", "api://knowledge", new() { ["tenant_id"] = "acme", ["sub"] = "dana" }));

        status.Should().Be(HttpStatusCode.Unauthorized, "the organisation's tokens carry the tenant in tid, so one that does not names no tenant");
    }

    [Fact]
    public void The_settings__report_what_cannot_work()
    {
        var options = new AccessOptions { AllowApiKeys = false };
        options.RoleMap["reader"] = ["knowledge.read_everything"];
        options.Issuers.Add(new TokenIssuer { Name = "a", Issuer = "https://a" });
        options.Issuers.Add(new TokenIssuer { Name = "a", Authority = "https://a" });

        options.Problems().Should().Contain(problem => problem.Contains("neither an Authority nor a SigningKey", StringComparison.Ordinal))
            .And.Contain(problem => problem.Contains("Two issuers", StringComparison.Ordinal))
            .And.Contain(problem => problem.Contains("knowledge.read_everything", StringComparison.Ordinal));
        new AccessOptions { AllowApiKeys = false }.Problems().Should().ContainSingle().Which.Should().Contain("No way to authenticate a caller");
    }

    private static string Token(SymmetricSecurityKey key, string issuer, string audience, Dictionary<string, object> claims)
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
        });
    }

    private async Task<(HttpStatusCode Status, Caller? Caller)> CallAsync(string token)
    {
        using var client = _app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, Cancellation);
        return (response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<Caller>(Cancellation) : null);
    }

    private sealed record Caller(string Tenant, string Subject, string Kind, IReadOnlyList<string> Permissions);
}

/// <summary>The role map and the two forms of a permission (L09, sections 1 and 3; C6.2).</summary>
[Trait("Category", "Unit")]
public sealed class RoleMapTests
{
    [Theory]
    [InlineData("knowledge.read_all", RagPermissions.KnowledgeRead)]
    [InlineData("rag.knowledge.read", RagPermissions.KnowledgeRead)]
    [InlineData("knowledge.write_all", RagPermissions.KnowledgeWrite)]
    [InlineData("knowledge.create", RagPermissions.KnowledgeCreate)]
    [InlineData("templates.publish", RagPermissions.TemplatesPublish)]
    [InlineData("sources.manage", RagPermissions.SourcesManage)]
    [InlineData("knowledge.admin", RagPermissions.AdminManage)]
    [InlineData(" rag.admin.manage ", RagPermissions.AdminManage)]
    [InlineData("knowledge.everything", null)]
    [InlineData("", null)]
    public void A_permission__is_read_in_either_form__and_kept_in_the_suite_form(string given, string? expected) =>
        RagPermissions.Normalise(given).Should().Be(expected);

    [Fact]
    public void A_mapped_role__holds_its_permissions__a_built_in_role_its_own__and_an_unknown_role_none()
    {
        var options = new AccessOptions();
        options.RoleMap["Knowledge.Reader"] = ["knowledge.read_all"];
        options.RoleMap["Knowledge.Curator"] = ["rag.knowledge.write", "templates.publish"];
        options.RoleMap["viewer"] = [];

        options.PermissionsOfRoles(["Knowledge.Reader"]).Should().BeEquivalentTo([RagPermissions.KnowledgeRead]);
        options.PermissionsOfRoles(["Knowledge.Reader", "Knowledge.Curator"]).Should().BeEquivalentTo([RagPermissions.KnowledgeRead, RagPermissions.KnowledgeWrite, RagPermissions.TemplatesPublish]);
        options.PermissionsOfRoles(["owner"]).Should().BeEquivalentTo(RagPermissions.All, "the platform's roles are known without a map");
        options.PermissionsOfRoles(["viewer"]).Should().BeEmpty("an entry of the map replaces a built-in role");
        options.PermissionsOfRoles(["Somebody.Else"]).Should().BeEmpty();
    }

    [Fact]
    public void A_tokens_roles_and_permissions__become_its_permissions__and_the_role_of_the_matrix_they_amount_to()
    {
        var options = new AccessOptions();
        options.RoleMap["kb-curator"] = ["knowledge.write_all"];
        var token = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("tenant_id", "acme"), new Claim("sub", "dana"), new Claim("roles", "[\"kb-curator\",\"unknown\"]"), new Claim("prism_permission", "knowledge.read_all templates.publish")],
            "jwt"));

        var mapped = TokenClaims.Map(token, options, options.Claims, "Token:test");

        mapped.FindAll(PrismRagClaimTypes.Permission).Select(claim => claim.Value).Should().BeEquivalentTo([RagPermissions.KnowledgeWrite, RagPermissions.KnowledgeRead, RagPermissions.TemplatesPublish]);
        mapped.FindFirstValue(PrismRagClaimTypes.WorkspaceRole).Should().Be("admin", "rag.knowledge.write amounts to the matrix's admin while the authoriser decides by the matrix");
        mapped.FindFirstValue(PrismRagClaimTypes.PrincipalKind).Should().Be("user");
    }

    [Fact]
    public void A_token_without_permissions_or_roles__holds_no_role__and_may_not_make_itself_a_key()
    {
        var options = new AccessOptions();
        var token = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", "acme"), new Claim("sub", "dana"), new Claim("prism_principal_kind", "key")], "jwt"));

        var mapped = TokenClaims.Map(token, options, options.Claims, "Token:test");

        mapped.FindFirstValue(PrismRagClaimTypes.WorkspaceRole).Should().BeNull();
        mapped.FindAll(PrismRagClaimTypes.Permission).Should().BeEmpty();
        mapped.FindFirstValue(PrismRagClaimTypes.PrincipalKind).Should().Be("user", "only an API key is a key");
    }

    [Theory]
    [InlineData(new[] { RagPermissions.AdminManage }, SharedKernel.WorkspaceRole.Owner)]
    [InlineData(new[] { RagPermissions.KnowledgeWrite }, SharedKernel.WorkspaceRole.Admin)]
    [InlineData(new[] { RagPermissions.KnowledgeCreate, RagPermissions.KnowledgeRead }, SharedKernel.WorkspaceRole.Editor)]
    [InlineData(new[] { RagPermissions.KnowledgeRead }, SharedKernel.WorkspaceRole.Viewer)]
    public void Permissions__amount_to_the_least_role_of_the_matrix_that_holds_them(string[] permissions, SharedKernel.WorkspaceRole role)
    {
        RagPermissions.RoleOf(permissions.ToHashSet(StringComparer.Ordinal)).Should().Be(role);
        RagPermissions.Of(role).Should().Contain(permissions);
    }
}

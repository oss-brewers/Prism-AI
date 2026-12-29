using PrismRag.Abstractions.Access;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>The API host's pipeline with the identity module, a probe that reports the request's workspace scope, and a stand-in for a key bound to a workspace.</summary>
internal sealed class WorkspaceApi : IAsyncDisposable
{
    public const string Password = "a long enough passphrase";

    /// <summary>A header that stands in for a credential bound to a workspace, such as an API key (WP-1.9): user, workspace and role.</summary>
    public const string BoundCredentialHeader = "X-Test-Bound-Credential";

    private readonly HashSet<Guid> _delivered = [];
    private readonly List<BrowserClient> _browsers = [];

    private WorkspaceApi(WebApplication app, RecordingEmailSender email)
    {
        App = app;
        Email = email;
    }

    public WebApplication App { get; }

    public RecordingEmailSender Email { get; }

    /// <summary>The connection string of the application's database.</summary>
    public string Database => App.Configuration.GetConnectionString(PersistenceOptions.ConnectionStringName)!;

    public static async Task<WorkspaceApi> StartAsync(PostgresFixture server, Microsoft.Extensions.Time.Testing.FakeTimeProvider? time = null)
    {
        var database = await IdentityHarness.MigratedDatabaseAsync(server);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:prismrag"] = database,
            ["Prism:Rag:Identity:Registration"] = "Open",
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddPrismRagTenancy();
        builder.Services.AddPrismRagPersistence(builder.Configuration, checkSchemaVersion: false);
        builder.Services.AddIdentityModule(builder.Configuration, builder.Environment);
        var email = new RecordingEmailSender();
        builder.Services.Replace(ServiceDescriptor.Singleton<IEmailSender>(email));
        if (time is not null)
        {
            builder.Services.AddSingleton<TimeProvider>(time);
        }
        var app = builder.Build();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers[BoundCredentialHeader].ToString() is { Length: > 0 } bound)
            {
                var parts = bound.Split(':');
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(PrismRagClaimTypes.UserId, parts[0]), new Claim(PrismRagClaimTypes.Workspace, parts[1]), new Claim(PrismRagClaimTypes.WorkspaceRole, parts[2])],
                    "TestKey"));
            }

            await next(context);
        });
        app.UseMiddleware<WorkspaceResolutionMiddleware>();
        app.UseAuthorization();
        app.MapIdentityEndpoints();
        app.MapGet("/test/scope", (IWorkspaceContext workspace) => Results.Ok(new ScopeProbe(workspace.Current, workspace.Role?.ToWireName())));
        app.MapGet("/test/credential", (HttpContext context) => Results.Ok(new CredentialProbe(
            context.User.FindFirstValue(PrismRagClaimTypes.Credential),
            context.User.FindFirstValue(PrismRagClaimTypes.UserId),
            [.. context.User.FindAll(PrismRagClaimTypes.Scope).Select(claim => claim.Value)]))).RequireAuthorization();
        app.MapGroup("/test/protected").RequireAuthorization().Protected().MapPost("/", () => Results.NoContent());
        app.MapGet("/api/v1/public/probe/{kind}/{id}", (string kind, string id, HttpContext context) =>
            EmbedGrant.Of(context.User) is { } grant && grant.Opens(kind, id) ? Results.Ok(grant) : Results.NotFound()).RequireAuthorization();
        await app.StartAsync(TestContext.Current.CancellationToken);
        return new WorkspaceApi(app, email);
    }

    /// <summary>Registers an account, delivers its events (so its personal workspace exists), and signs it in.</summary>
    public async Task<(BrowserClient Browser, UserId User)> SignedInAsync(string email, string name)
    {
        var browser = NewBrowser();
        await browser.RefreshAntiforgeryAsync();
        (await browser.PostAsync("/api/v1/auth/register", new RegisterRequest(email, Password, name))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        await DeliverEventsAsync();

        // The installation sends email, so the address is confirmed with the link of its email before it signs in (FR-ID-004).
        (await browser.PostAsync("/api/v1/auth/email/confirm", new ConfirmEmailRequest(Email.LastToken))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(email, Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.RefreshAntiforgeryAsync();
        var me = await (await browser.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<ProfileResponse>(TestContext.Current.CancellationToken);
        return (browser, me!.Id);
    }

    /// <summary>A client of its own, disposed with the application.</summary>
    public BrowserClient NewBrowser()
    {
        // Credentials go over HTTPS only, outside development.
        var client = App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        var browser = new BrowserClient(client);
        _browsers.Add(browser);
        return browser;
    }

    public Task<int> DeliverEventsAsync() => EventDelivery.DeliverAsync(App.Services, TimeProvider.System, _delivered);

    public async ValueTask DisposeAsync()
    {
        foreach (var browser in _browsers)
        {
            browser.Dispose();
        }

        var database = App.Configuration.GetConnectionString(PersistenceOptions.ConnectionStringName);
        await App.DisposeAsync();
        using var connection = new Npgsql.NpgsqlConnection(database);
        Npgsql.NpgsqlConnection.ClearPool(connection);
    }
}

internal sealed record ScopeProbe(WorkspaceId? Workspace, string? Role);

internal sealed record CredentialProbe(string? Credential, string? User, IReadOnlyList<string> Scopes);

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class WorkspaceResolutionTests(PostgresFixture server) : IAsyncLifetime
{
    private WorkspaceApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await WorkspaceApi.StartAsync(server);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task No_header__a_signed_in_user_acts_in_the_personal_workspace()
    {
        var (browser, user) = await _api.SignedInAsync("priya@example.com", "Priya");
        var personal = (await ListAsync(browser)).Single(workspace => workspace.IsPersonal);

        var scope = await ProbeAsync(browser);

        scope.Should().Be(new ScopeProbe(personal.Id, "owner"));
        personal.OwnerUserId.Should().Be(user);
    }

    [Fact]
    public async Task Header__switches_a_session_caller_to_another_workspace_of_theirs__and_back()
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var created = await browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Research"));
        var team = (await created.Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation))!;
        var personal = (await ListAsync(browser)).Single(workspace => workspace.IsPersonal);

        browser.Workspace = team.Id;
        var switched = await ProbeAsync(browser);
        browser.Workspace = null;
        var back = await ProbeAsync(browser);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        created.Headers.Location!.ToString().Should().Be($"/api/v1/workspaces/{team.Id}");
        (await ListAsync(browser)).Select(workspace => workspace.Name).Should().Equal(PersonalWorkspaceProvisioner.DefaultName, "Research");
        switched.Should().Be(new ScopeProbe(team.Id, "owner"));
        back.Workspace.Should().Be(personal.Id);
    }

    [Fact]
    public async Task Header__naming_a_workspace_the_caller_is_not_a_member_of__is_a_404()
    {
        var (owner, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var (stranger, _) = await _api.SignedInAsync("eve@example.com", "Eve");
        var theirs = (await ListAsync(owner)).Single();

        stranger.Workspace = theirs.Id;
        var response = await stranger.GetAsync("/test/scope");
        var unknown = await stranger.GetAsync($"/api/v1/workspaces/{theirs.Id}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeOfAsync(response)).Should().Be(WorkspaceResolutionCodes.NotMember);
        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Bound_credential__acts_in_its_workspace__and_a_header_naming_another_is_refused()
    {
        var (owner, user) = await _api.SignedInAsync("priya@example.com", "Priya");
        var personal = (await ListAsync(owner)).Single();
        var other = WorkspaceId.New();
        var key = _api.NewBrowser();
        key.Headers[WorkspaceApi.BoundCredentialHeader] = $"{user}:{personal.Id}:editor";

        var bound = await ProbeAsync(key);
        key.Workspace = other;
        var mismatch = await key.GetAsync("/test/scope");

        bound.Should().Be(new ScopeProbe(personal.Id, "editor"));
        mismatch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeOfAsync(mismatch)).Should().Be(WorkspaceResolutionCodes.Mismatch);
    }

    [Fact]
    public async Task Removed_member__is_refused_on_the_next_request()
    {
        var (owner, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var (sam, samId) = await _api.SignedInAsync("sam@example.com", "Sam");
        var team = await (await owner.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest("Team"))).Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation);
        await owner.PostAsync($"/api/v1/workspaces/{team!.Id}/invitations", new InviteMemberRequest("sam@example.com"));
        (await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        sam.Workspace = team.Id;
        var before = await ProbeAsync(sam);

        (await owner.DeleteAsync($"/api/v1/workspaces/{team.Id}/members/{samId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var after = await sam.GetAsync("/test/scope");

        before.Should().Be(new ScopeProbe(team.Id, "editor"));
        after.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static async Task<List<WorkspaceResponse>> ListAsync(BrowserClient browser) =>
        (await (await browser.GetAsync("/api/v1/workspaces")).Content.ReadFromJsonAsync<List<WorkspaceResponse>>(Cancellation))!;

    private static async Task<ScopeProbe> ProbeAsync(BrowserClient browser)
    {
        var response = await browser.GetAsync("/test/scope");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ScopeProbe>(Cancellation))!;
    }

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        JsonElement.Parse(await response.Content.ReadAsStringAsync(Cancellation)).GetProperty("code").GetString();
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class WorkspaceEndpointsTests(PostgresFixture server) : IAsyncLifetime
{
    private WorkspaceApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await WorkspaceApi.StartAsync(server);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Workspace__is_created_read_renamed_and_deleted()
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var team = await CreateAsync(browser, "Team");

        var read = await browser.GetAsync($"/api/v1/workspaces/{team.Id}");
        var renamed = await browser.PatchAsync($"/api/v1/workspaces/{team.Id}", new RenameWorkspaceRequest("Research"));
        var badName = await browser.PatchAsync($"/api/v1/workspaces/{team.Id}", new RenameWorkspaceRequest(""));
        var deleted = await browser.DeleteAsync($"/api/v1/workspaces/{team.Id}");
        var gone = await browser.GetAsync($"/api/v1/workspaces/{team.Id}");

        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await renamed.Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation))!.Name.Should().Be("Research");
        badName.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        deleted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await browser.DeleteAsync($"/api/v1/workspaces/{team.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest(" "))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Invitation__is_sent_listed_accepted_and_the_member_managed()
    {
        var (owner, ownerId) = await _api.SignedInAsync("priya@example.com", "Priya");
        var (sam, samId) = await _api.SignedInAsync("sam@example.com", "Sam");
        var team = await CreateAsync(owner, "Team");

        var invited = await owner.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("sam@example.com", "viewer"));
        var invitations = await (await owner.GetAsync($"/api/v1/workspaces/{team.Id}/invitations")).Content.ReadFromJsonAsync<List<InvitationResponse>>(Cancellation);
        var accepted = await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null);
        var members = await (await sam.GetAsync($"/api/v1/workspaces/{team.Id}/members")).Content.ReadFromJsonAsync<List<MemberResponse>>(Cancellation);
        var promoted = await owner.PatchAsync($"/api/v1/workspaces/{team.Id}/members/{samId}", new ChangeMemberRoleRequest("admin"));
        var transferred = await owner.PostAsync($"/api/v1/workspaces/{team.Id}/transfer", new TransferOwnershipRequest(samId));
        var left = await owner.DeleteAsync($"/api/v1/workspaces/{team.Id}/members/{ownerId}");

        invited.StatusCode.Should().Be(HttpStatusCode.Created);
        invitations.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Email = "sam@example.com", Role = "viewer", Status = "pending" });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await accepted.Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation))!.Role.Should().Be("viewer");
        members!.Select(member => (member.Email, member.Role)).Should().Equal(("priya@example.com", "owner"), ("sam@example.com", "viewer"));
        promoted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        transferred.StatusCode.Should().Be(HttpStatusCode.NoContent);
        left.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await (await sam.GetAsync($"/api/v1/workspaces/{team.Id}")).Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation))!.Role.Should().Be("owner");
        (await owner.GetAsync($"/api/v1/workspaces/{team.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Invitation__is_declined_or_revoked_and_a_member_removed()
    {
        var (owner, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var (sam, samId) = await _api.SignedInAsync("sam@example.com", "Sam");
        var team = await CreateAsync(owner, "Team");
        await owner.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("sam@example.com"));
        var declined = await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/decline", null);
        var second = await (await owner.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("sam@example.com"))).Content.ReadFromJsonAsync<InvitationResponse>(Cancellation);
        var revoked = await owner.DeleteAsync($"/api/v1/workspaces/{team.Id}/invitations/{second!.Id}");
        var refused = await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null);
        await owner.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("sam@example.com"));
        await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null);

        var removed = await owner.DeleteAsync($"/api/v1/workspaces/{team.Id}/members/{samId}");

        declined.StatusCode.Should().Be(HttpStatusCode.NoContent);
        revoked.StatusCode.Should().Be(HttpStatusCode.NoContent);
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        removed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await sam.GetAsync($"/api/v1/workspaces/{team.Id}/members")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Editor__is_refused_management_with_a_403()
    {
        var (owner, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var (sam, _) = await _api.SignedInAsync("sam@example.com", "Sam");
        var team = await CreateAsync(owner, "Team");
        await owner.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("sam@example.com"));
        await sam.PostAsync($"/api/v1/invitations/{Uri.EscapeDataString(_api.Email.LastToken)}/accept", null);

        var invite = await sam.PostAsync($"/api/v1/workspaces/{team.Id}/invitations", new InviteMemberRequest("eve@example.com"));
        var list = await sam.GetAsync($"/api/v1/workspaces/{team.Id}/invitations");

        invite.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("GET", "/api/v1/workspaces/not-an-id")]
    [InlineData("PATCH", "/api/v1/workspaces/not-an-id")]
    [InlineData("DELETE", "/api/v1/workspaces/not-an-id")]
    [InlineData("POST", "/api/v1/workspaces/not-an-id/transfer")]
    [InlineData("GET", "/api/v1/workspaces/not-an-id/members")]
    [InlineData("PATCH", "/api/v1/workspaces/{workspace}/members/not-an-id")]
    [InlineData("DELETE", "/api/v1/workspaces/{workspace}/members/not-an-id")]
    [InlineData("GET", "/api/v1/workspaces/not-an-id/invitations")]
    [InlineData("POST", "/api/v1/workspaces/not-an-id/invitations")]
    [InlineData("DELETE", "/api/v1/workspaces/not-an-id/invitations/0198b3a0-0000-7000-8000-000000000000")]
    public async Task Malformed_id__is_answered_as_a_missing_workspace(string method, string path)
    {
        var (browser, _) = await _api.SignedInAsync("priya@example.com", "Priya");
        var personal = (await (await browser.GetAsync("/api/v1/workspaces")).Content.ReadFromJsonAsync<List<WorkspaceResponse>>(Cancellation))!.Single();
        object? body = method switch
        {
            "PATCH" when path.Contains("members", StringComparison.Ordinal) => new ChangeMemberRoleRequest("viewer"),
            "PATCH" => new RenameWorkspaceRequest("Name"),
            "POST" when path.EndsWith("transfer", StringComparison.Ordinal) => new TransferOwnershipRequest(UserId.New()),
            "POST" => new InviteMemberRequest("sam@example.com"),
            _ => null,
        };

        var response = await browser.SendAsync(new HttpMethod(method), path.Replace("{workspace}", personal.Id.ToString(), StringComparison.Ordinal), body);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Anonymous_caller__is_refused_with_a_401()
    {
        var browser = _api.NewBrowser();
        await browser.RefreshAntiforgeryAsync();

        (await browser.GetAsync("/api/v1/workspaces")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await browser.PostAsync("/api/v1/invitations/token/accept", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static async Task<WorkspaceResponse> CreateAsync(BrowserClient browser, string name)
    {
        var response = await browser.PostAsync("/api/v1/workspaces", new CreateWorkspaceRequest(name));
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<WorkspaceResponse>(Cancellation))!;
    }
}

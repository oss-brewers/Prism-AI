using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The administration console's routes (WP-9.2, FR-ADM-001, 002, 005) through the whole API host: every one refuses
/// anyone but a platform administrator; a deactivated user cannot sign in; a password an administrator sets ends the
/// user's sessions; the platform keeps an active platform administrator; and the system status, the plugin inventory,
/// the dead letters and the registration mode answer as the console needs.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed partial class AdminEndpointsTests(PostgresFixture server) : IAsyncLifetime
{
    private LifecycleApi _api = null!;
    private ApiUser _administrator = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _api = await LifecycleApi.StartAsync(server, workers: false);
        _administrator = await BootstrapAsync();
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Every_admin_route__refuses_a_signed_in_user_who_is_not_a_platform_administrator__and_an_anonymous_caller()
    {
        var member = await _api.SignUpAsync("Member");
        var anonymous = _api.NewBrowser();
        await anonymous.RefreshAntiforgeryAsync();
        var routes = EndpointSecurityMetadata.Describe(((IEndpointRouteBuilder)_api.Host.App).DataSources)
            .Where(route => route.Pattern.StartsWith("/api/v1/admin/", StringComparison.Ordinal))
            .ToList();
        var failures = new List<string>();

        foreach (var route in routes)
        {
            if (route.Security is not PlatformAdminEndpoint)
            {
                failures.Add($"{route.Pattern} is under /admin but does not require a platform administrator");
                continue;
            }

            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, match => match.Groups["name"].Value == "userId" ? member.Id.ToString() : "x");
                using var asMember = await member.Browser.SendAsync(new HttpMethod(method), path, null);
                using var asAnonymous = await anonymous.SendAsync(new HttpMethod(method), path, null);
                if (asMember.StatusCode != HttpStatusCode.Forbidden)
                {
                    failures.Add($"{method} {route.Pattern} as a member: expected 403, got {(int)asMember.StatusCode}");
                }

                if (asAnonymous.StatusCode != HttpStatusCode.Unauthorized)
                {
                    failures.Add($"{method} {route.Pattern} anonymous: expected 401, got {(int)asAnonymous.StatusCode}");
                }
            }
        }

        routes.Select(route => route.Pattern.TrimEnd('/')).Should().Contain(
        [
            "/api/v1/admin/users", "/api/v1/admin/users/{userId}/deactivate", "/api/v1/admin/users/{userId}/password", "/api/v1/admin/users/{userId}/platform-admin",
            "/api/v1/admin/workspaces", "/api/v1/admin/status", "/api/v1/admin/settings", "/api/v1/admin/plugins", "/api/v1/admin/jobs/dead-letters", "/api/v1/admin/audit",
        ]);
        failures.Should().BeEmpty();
        (await LifecycleApi.ReadAsync<ProfileResponse>(await member.Browser.GetAsync("/api/v1/me"))).Id.Should().Be(member.Id, "nothing the member tried changed their account");
    }

    [Fact]
    public async Task Deactivate__blocks_sign_in_and_ends_the_users_sessions__and_activate_lets_them_in_again()
    {
        var user = await CreateAndSignInAsync("Deactivated");

        var deactivated = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.PostAsync($"/api/v1/admin/users/{user.Id}/deactivate", null));
        var session = await user.Browser.GetAsync("/api/v1/me");
        var fresh = _api.NewBrowser();
        await fresh.RefreshAntiforgeryAsync();
        var refused = await fresh.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, ApiTestHost.Password));
        await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.PostAsync($"/api/v1/admin/users/{user.Id}/activate", null));
        var admitted = await fresh.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, ApiTestHost.Password));

        deactivated.GetProperty("status").GetString().Should().Be("deactivated");
        session.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the user's session ended");
        refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await LifecycleApi.CodeOfAsync(refused)).Should().Be(IdentityErrorCodes.InvalidCredentials);
        admitted.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'admin.user_deactivate' AND target_id = @p0 AND actor = @p1", user.Id.ToString(), _administrator.Id.Value)).Should().Be(1);
    }

    [Fact]
    public async Task Reset_password__ends_every_session_of_the_user__and_only_the_new_password_signs_in()
    {
        var user = await CreateAndSignInAsync("Reset");
        const string NewPassword = "another long passphrase";

        (await _administrator.Browser.PostAsync($"/api/v1/admin/users/{user.Id}/password", new { newPassword = NewPassword })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var session = await user.Browser.GetAsync("/api/v1/me");
        var fresh = _api.NewBrowser();
        await fresh.RefreshAntiforgeryAsync();
        var old = await fresh.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, ApiTestHost.Password));
        var current = await fresh.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, NewPassword));
        var tooShort = await _administrator.Browser.PostAsync($"/api/v1/admin/users/{user.Id}/password", new { newPassword = "short" });

        session.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        old.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        current.StatusCode.Should().Be(HttpStatusCode.NoContent);
        tooShort.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Last_platform_administrator__cannot_be_revoked_deactivated_or_deleted__until_another_is_made()
    {
        var self = _administrator.Id;

        var revoke = await _administrator.Browser.DeleteAsync($"/api/v1/admin/users/{self}/platform-admin");
        var deactivate = await _administrator.Browser.PostAsync($"/api/v1/admin/users/{self}/deactivate", null);
        var delete = await _administrator.Browser.DeleteAsync($"/api/v1/admin/users/{self}");
        var second = await CreateAndSignInAsync("Second");
        var granted = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.SendAsync(HttpMethod.Put, $"/api/v1/admin/users/{second.Id}/platform-admin", null));
        await SignInAgainAsync(second);
        var revokedFirst = await LifecycleApi.ReadAsync<JsonElement>(await second.Browser.DeleteAsync($"/api/v1/admin/users/{self}/platform-admin"));
        var firstSession = await _administrator.Browser.GetAsync("/api/v1/admin/users");
        var revokeLast = await second.Browser.DeleteAsync($"/api/v1/admin/users/{second.Id}/platform-admin");

        foreach (var refused in new[] { revoke, deactivate, delete, revokeLast })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await LifecycleApi.CodeOfAsync(refused)).Should().Be(IdentityErrorCodes.LastPlatformAdmin);
        }

        granted.GetProperty("isPlatformAdmin").GetBoolean().Should().BeTrue();
        revokedFirst.GetProperty("isPlatformAdmin").GetBoolean().Should().BeFalse();
        firstSession.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a revocation ends the sessions that carried the administrator's claim");
    }

    [Fact]
    public async Task Users_and_workspaces__are_listed_searched_created_and_deleted__as_the_rules_allow()
    {
        var created = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.PostAsync("/api/v1/admin/users", new { email = "Created.Person@Example.com", displayName = "Created Person", password = ApiTestHost.Password }));
        var taken = await _administrator.Browser.PostAsync("/api/v1/admin/users", new { email = "created.person@example.com", displayName = "Again", password = ApiTestHost.Password });
        var owner = await _api.SignUpAsync("Owner");
        var team = await LifecycleApi.TeamAsync(owner, "Admin Team");
        var found = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/users?search=created.person"));
        var page = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/users?limit=1"));
        var next = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync($"/api/v1/admin/users?limit=1&cursor={page.GetProperty("nextCursor").GetString()}"));
        var workspaces = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/workspaces?search=admin%20team"));
        var ownerDelete = await _administrator.Browser.DeleteAsync($"/api/v1/admin/users/{owner.Id}");
        var personal = await _administrator.Browser.DeleteAsync($"/api/v1/admin/workspaces/{owner.Personal}");
        var deleted = await _administrator.Browser.DeleteAsync($"/api/v1/admin/workspaces/{team}");
        var afterwards = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/workspaces?search=admin%20team"));

        created.GetProperty("email").GetString().Should().Be("created.person@example.com");
        created.GetProperty("emailConfirmed").GetBoolean().Should().BeTrue("an administrator vouches for the address");
        created.GetProperty("status").GetString().Should().Be("active");
        taken.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await LifecycleApi.CodeOfAsync(taken)).Should().Be(IdentityErrorCodes.EmailTaken);
        found.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("displayName").GetString()).Should().Equal("Created Person");
        page.GetProperty("items").GetArrayLength().Should().Be(1);
        next.GetProperty("items")[0].GetProperty("id").GetString().Should().NotBe(page.GetProperty("items")[0].GetProperty("id").GetString());
        var listed = workspaces.GetProperty("items").EnumerateArray().Single();
        listed.GetProperty("name").GetString().Should().Be("Admin Team");
        listed.GetProperty("ownerEmail").GetString().Should().Be(owner.Email);
        listed.GetProperty("memberCount").GetInt32().Should().Be(1);
        ownerDelete.StatusCode.Should().Be(HttpStatusCode.Conflict, "the owner of a team must hand it on first");
        (await LifecycleApi.CodeOfAsync(ownerDelete)).Should().Be(IdentityErrorCodes.OwnsWorkspaces);
        personal.StatusCode.Should().Be(HttpStatusCode.Conflict);
        deleted.StatusCode.Should().Be(HttpStatusCode.Accepted);
        afterwards.GetProperty("items").GetArrayLength().Should().Be(0);
        (await _administrator.Browser.DeleteAsync($"/api/v1/admin/users/{owner.Id}")).StatusCode.Should().Be(HttpStatusCode.Accepted, "the team is deleted, so the account can go");
        (await owner.Browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Registration_mode__set_at_run_time__closes_and_opens_registration_without_a_restart()
    {
        var closed = await _administrator.Browser.SendAsync(HttpMethod.Put, "/api/v1/admin/settings/identity.registration", new { value = "closed" });
        var refused = await RegisterAsync("closed");
        var invalid = await _administrator.Browser.SendAsync(HttpMethod.Put, "/api/v1/admin/settings/identity.registration", new { value = "sometimes" });
        var reset = await _administrator.Browser.DeleteAsync("/api/v1/admin/settings/identity.registration");
        var accepted = await RegisterAsync("open");

        closed.StatusCode.Should().Be(HttpStatusCode.NoContent);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await LifecycleApi.CodeOfAsync(refused)).Should().Be(IdentityErrorCodes.RegistrationClosed);
        invalid.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        reset.StatusCode.Should().Be(HttpStatusCode.NoContent);
        accepted.StatusCode.Should().Be(HttpStatusCode.Accepted, "the configured mode, open, applies again");
    }

    [Fact]
    public async Task Status_plugins_and_settings__answer_with_the_hosts_dependencies_queues_plugins_and_catalogue()
    {
        var status = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/status"));
        var plugins = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/plugins"));
        var settings = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/settings"));

        status.GetProperty("dependencies").EnumerateArray().Select(dependency => dependency.GetProperty("name").GetString()).Should().Contain(["database", "JobQueue", "BlobStore", "SearchIndex"]);
        status.GetProperty("dependencies").EnumerateArray().Single(dependency => dependency.GetProperty("name").GetString() == "database").GetProperty("state").GetString().Should().Be("healthy");
        await Eventually.BecomesTrueAsync(
            async () => (await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/status"))).GetProperty("hosts").EnumerateArray()
                .Any(host => host.GetProperty("kind").GetString() == "api" && host.GetProperty("state").GetString() == "running"),
            "the API host writes its heartbeat when it starts",
            TimeSpan.FromSeconds(30),
            Cancellation);
        var memory = plugins.EnumerateArray().Single(plugin => plugin.GetProperty("id").GetString() == "testing.memory");
        memory.GetProperty("status").GetString().Should().Be("enabled");
        memory.GetProperty("providers").EnumerateArray().Should().Contain(provider => provider.GetProperty("port").GetString() == "JobQueue" && provider.GetProperty("selected").GetBoolean());
        settings.EnumerateArray().Select(setting => setting.GetProperty("name").GetString()).Should().Contain(["logging.level", "identity.registration", "jobs.concurrency", "ratelimit.management_per_minute"]);
        settings.EnumerateArray().Single(setting => setting.GetProperty("name").GetString() == "identity.registration").GetProperty("choices").GetArrayLength().Should().Be(4);
    }

    [Fact]
    public async Task Dead_letters__are_listed_with_their_error_and_payload_summary__re_driven_once_and_discarded()
    {
        var queue = _api.Host.App.Services.GetRequiredService<IJobQueue>();
        var workspace = WorkspaceId.New();
        foreach (var id in new[] { "redriven", "discarded" })
        {
            await queue.EnqueueAsync(new JobEnvelope { JobId = id, Queue = "admin-tests", JobType = "tests.admin", Workspace = workspace, Routing = new Dictionary<string, string> { ["document"] = $"doc-{id}", ["traceparent"] = "00-hidden" } }, null, Cancellation);
            var leased = await queue.LeaseAsync(new LeaseRequest("admin-tests", 1, TimeSpan.FromMinutes(1)), Cancellation);
            await queue.DeadLetterAsync(leased.Single().Token, $"Gave up after 5 attempt(s): {id} failed", Cancellation);
        }

        var listed = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/jobs/dead-letters?queue=admin-tests"));
        var items = listed.GetProperty("items").EnumerateArray().ToList();
        var redriven = items.Single(item => item.GetProperty("jobId").GetString() == "redriven").GetProperty("id").GetString();
        var discarded = items.Single(item => item.GetProperty("jobId").GetString() == "discarded").GetProperty("id").GetString();
        var first = await _administrator.Browser.PostAsync($"/api/v1/admin/jobs/dead-letters/{redriven}/redrive", null);
        var second = await _administrator.Browser.PostAsync($"/api/v1/admin/jobs/dead-letters/{redriven}/redrive", null);
        var discard = await _administrator.Browser.DeleteAsync($"/api/v1/admin/jobs/dead-letters/{discarded}");
        var after = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.GetAsync("/api/v1/admin/jobs/dead-letters?queue=admin-tests"));

        listed.GetProperty("supported").GetBoolean().Should().BeTrue();
        items.Should().HaveCount(2);
        var shown = items.Single(item => item.GetProperty("jobId").GetString() == "redriven");
        shown.GetProperty("error").GetString().Should().Be("Gave up after 5 attempt(s): redriven failed");
        shown.GetProperty("payloadSummary").GetString().Should().Be("document=doc-redriven", "the trace context is left out");
        shown.GetProperty("jobType").GetString().Should().Be("tests.admin");
        shown.GetProperty("workspace").GetString().Should().Be(workspace.ToString());
        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.NotFound, "a dead letter is re-driven once");
        (await LifecycleApi.CodeOfAsync(second)).Should().Be("job.dead_letter_not_found");
        discard.StatusCode.Should().Be(HttpStatusCode.NoContent);
        after.GetProperty("items").GetArrayLength().Should().Be(0);
        (await queue.GetStatsAsync("admin-tests", Cancellation)).Should().BeEquivalentTo(new { Ready = 1, DeadLettered = 0 }, "the re-driven job waits on its queue again");
        (await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action IN ('job.redrive', 'job.discard') AND outcome = 'success'")).Should().Be(2);
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();

    private async Task<ApiUser> BootstrapAsync()
    {
        var browser = _api.NewBrowser();
        const string Email = "platform-admin@example.com";
        await browser.RefreshAntiforgeryAsync();
        (await browser.PostAsync("/api/v1/auth/bootstrap", new BootstrapRequest(ApiTestHost.BootstrapCode, Email, ApiTestHost.Password, "Platform Admin"))).StatusCode.Should().Be(HttpStatusCode.Created);
        (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(Email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await browser.RefreshAntiforgeryAsync();
        var profile = await LifecycleApi.ReadAsync<ProfileResponse>(await browser.GetAsync("/api/v1/me"));
        return new ApiUser(browser, profile.Id, Email, "Platform Admin", default);
    }

    // An account the administrator creates, signed in in a browser of its own.
    private async Task<ApiUser> CreateAndSignInAsync(string name)
    {
        var email = $"user-{IdFactory.System.NewGuid():N}@example.com";
        var created = await LifecycleApi.ReadAsync<JsonElement>(await _administrator.Browser.PostAsync("/api/v1/admin/users", new { email, displayName = name, password = ApiTestHost.Password }));
        var user = new ApiUser(_api.NewBrowser(), UserId.Parse(created.GetProperty("id").GetString()!), email, name, default);
        await SignInAgainAsync(user);
        return user;
    }

    private static async Task SignInAgainAsync(ApiUser user)
    {
        await user.Browser.RefreshAntiforgeryAsync();
        (await user.Browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest(user.Email, ApiTestHost.Password))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await user.Browser.RefreshAntiforgeryAsync();
    }

    private async Task<HttpResponseMessage> RegisterAsync(string name)
    {
        var browser = _api.NewBrowser();
        await browser.RefreshAntiforgeryAsync();
        return await browser.PostAsync("/api/v1/auth/register", new RegisterRequest($"{name}-{IdFactory.System.NewGuid():N}@example.com", ApiTestHost.Password, name));
    }
}

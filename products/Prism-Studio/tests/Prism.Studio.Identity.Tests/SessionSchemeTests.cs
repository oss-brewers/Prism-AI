using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>T4.1, <c>SessionSchemeTests</c> (L08, section 1.1): the session cookie's attributes, the session's two expiry times as the person reads
/// them, the forgery token issued to an anonymous visitor and again at sign-in, and the person's sessions, listed and ended.</summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class SessionSchemeTests(PostgresFixture server) : IAsyncLifetime
{
    private IdentityApiHost _host = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _host = await IdentityApiHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task The_session_cookie__is_host_prefixed_secure_http_only_and_lax__and_the_person_reads_its_two_expiries()
    {
        var account = await _host.SignUpAsync("Cookie");
        var session = account.Browser.SetCookies.Last(header => header.StartsWith("__Host-prism-studio=", StringComparison.Ordinal)).ToLowerInvariant();
        var me = await (await account.Browser.GetAsync("/api/v1/me")).Content.ReadFromJsonAsync<JsonElement>(Cancellation);

        session.Should().Contain("secure").And.Contain("httponly").And.Contain("samesite=lax").And.Contain("path=/").And.NotContain("domain=");
        var options = _host.App.Services.GetRequiredService<IdentityModuleOptions>();
        var idle = me.GetProperty("session").GetProperty("idleExpiresAt").GetDateTimeOffset();
        var absolute = me.GetProperty("session").GetProperty("absoluteExpiresAt").GetDateTimeOffset();
        (absolute - idle).Should().BeCloseTo(options.SessionAbsoluteExpiration - options.SessionSlidingExpiration, TimeSpan.FromMinutes(1));
        (idle - DateTimeOffset.UtcNow).Should().BeCloseTo(options.SessionSlidingExpiration, TimeSpan.FromMinutes(1), "idle 8 hours");
        (absolute - DateTimeOffset.UtcNow).Should().BeCloseTo(options.SessionAbsoluteExpiration, TimeSpan.FromMinutes(1), "at the latest 7 days");
        me.GetProperty("email").GetString().Should().Be(account.Email);
        me.GetProperty("workspaces").GetArrayLength().Should().Be(0, "workspaces are the Workspaces module's, from T4.2");
    }

    [Fact]
    public async Task The_forgery_token__is_a_readable_cookie_sent_back_in_a_header__and_is_issued_again_at_sign_in()
    {
        var browser = await _host.BrowserAsync();
        var anonymous = browser.SetCookies.Last(header => header.StartsWith(ForgeryCookie + "=", StringComparison.Ordinal));
        var account = await _host.SignUpAsync("Forgery");
        var signedIn = account.Browser.SetCookies.Last(header => header.StartsWith(ForgeryCookie + "=", StringComparison.Ordinal));

        anonymous.ToLowerInvariant().Should().NotContain("httponly", "the web client reads it").And.Contain("samesite=strict");
        browser.SetCookies.Should().Contain(header => header.StartsWith("__Host-prism-studio-af=", StringComparison.Ordinal) && header.Contains("httponly", StringComparison.OrdinalIgnoreCase),
            "the framework's own half stays out of the page's reach");
        signedIn.Should().NotBe(anonymous, "a token belongs to its user");

        var refused = await account.Browser.PostAsync("/api/v1/me/password", new ChangePasswordRequest(IdentityApiHost.Password, "another long passphrase"), withAntiforgery: false);
        var accepted = await account.Browser.PostAsync("/api/v1/me/password", new ChangePasswordRequest(IdentityApiHost.Password, "another long passphrase"));

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await IdentityApiHost.CodeOfAsync(refused)).Should().Be(IdentityErrorCodes.AntiforgeryFailed);
        accepted.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task The_sessions__are_listed_with_their_agent_and_address__and_one_or_all_are_ended()
    {
        var account = await _host.SignUpAsync("Many");
        var (other, _) = await _host.SignInAsync(account.Email);
        var listed = await (await account.Browser.GetAsync("/api/v1/me/sessions")).Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        var items = listed.GetProperty("items").EnumerateArray().ToList();

        items.Should().HaveCount(2);
        items.Should().ContainSingle(item => item.GetProperty("current").GetBoolean());
        var foreign = items.Single(item => !item.GetProperty("current").GetBoolean()).GetProperty("id").GetString();

        (await account.Browser.DeleteAsync($"/api/v1/me/sessions/{foreign}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await other.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the session ended on the server");
        (await account.Browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await account.Browser.DeleteAsync("/api/v1/me/sessions/nothing-of-mine")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await account.Browser.DeleteAsync("/api/v1/me/sessions")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await account.Browser.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "sign out everywhere ends this one too");
    }

    private const string ForgeryCookie = "prism-studio-csrf";
}

/// <summary>T4.1, <c>SignInThrottleTests</c> (L08, section 1.1): 5 failures for an account in 15 minutes delay its next attempt, by a minute and
/// then twice as long each time up to 15 minutes; 20 failures from one address do the same for the address.</summary>
public sealed class SignInThrottleTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_delay__is_a_minute_then_doubles__up_to_fifteen() =>
        Enumerable.Range(0, 6).Select(beyond => User.SignInDelay(beyond, TimeSpan.FromMinutes(15)).TotalMinutes).Should().Equal(1, 2, 4, 8, 15, 15);

    [Fact]
    public void An_account__is_delayed_from_its_fifth_failure_in_the_window__and_a_failure_after_the_window_starts_again()
    {
        var user = User.Create(UserId.New(), "throttle@example.com", "Throttle", "hash", isPlatformAdmin: false, Start).Value;
        var lockout = TimeSpan.FromMinutes(15);
        for (var i = 0; i < 4; i++)
        {
            user.RecordFailedSignIn(Start, 5, lockout);
        }

        user.CanSignIn(Start).Should().BeTrue("four failures delay nothing");
        user.RecordFailedSignIn(Start, 5, lockout);
        user.LockedUntil.Should().Be(Start.AddMinutes(1));
        user.RecordFailedSignIn(Start.AddMinutes(1), 5, lockout);
        user.LockedUntil.Should().Be(Start.AddMinutes(3), "the sixth waits two minutes");

        user.RecordFailedSignIn(Start.AddMinutes(20), 5, lockout);
        user.FailedSignIns.Should().Be(1, "a failure after the window counts afresh");
        user.RecordSignIn(Start.AddMinutes(21));
        user.FailedSignIns.Should().Be(0);
    }

    [Fact]
    public void An_address__waits_from_its_twentieth_failure__doubling__and_the_window_forgets_it()
    {
        var time = new FakeTimeProvider(Start);
        var throttle = new SignInThrottle(new IdentityModuleOptions(), time);
        for (var i = 0; i < 19; i++)
        {
            throttle.Failed("203.0.113.7");
        }

        throttle.WaitOf("203.0.113.7").Should().BeNull();
        throttle.Failed("203.0.113.7");
        throttle.WaitOf("203.0.113.7").Should().Be(TimeSpan.FromMinutes(1));
        throttle.WaitOf("198.51.100.1").Should().BeNull("another address is not held");
        throttle.Failed("203.0.113.7");
        throttle.WaitOf("203.0.113.7").Should().Be(TimeSpan.FromMinutes(2));

        time.Advance(TimeSpan.FromMinutes(16));
        throttle.WaitOf("203.0.113.7").Should().BeNull();
        throttle.Failed("203.0.113.7");
        throttle.WaitOf("203.0.113.7").Should().BeNull("the window starts again");
    }
}

/// <summary>The address limit through the route: the 21st failed sign-in from one address, for whatever account, waits with Retry-After.</summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class SignInThrottleRouteTests(PostgresFixture server) : IAsyncLifetime
{
    private IdentityApiHost _host = null!;

    public async ValueTask InitializeAsync() => _host = await IdentityApiHost.StartAsync(server);

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Twenty_failures_from_one_address__hold_its_next_attempt__even_for_another_account()
    {
        var browser = await _host.BrowserAsync();
        for (var i = 0; i < 20; i++)
        {
            (await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest($"nobody-{i}@example.com", "wrong"))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        var held = await browser.PostAsync("/api/v1/auth/sign-in", new SignInRequest("somebody@example.com", "wrong"));

        held.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await IdentityApiHost.CodeOfAsync(held)).Should().Be(StudioErrors.RateLimited);
        held.Headers.RetryAfter.Should().NotBeNull();
    }
}

/// <summary>The address limit across a deployment's instances (L08, section 1.1; STATUS, an item of T12.3): where the host has Studio's store, two
/// instances count an address's failures together, and both hold it from its twentieth.</summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class SharedSignInThrottleTests(PostgresFixture server)
{
    [Fact]
    public async Task Failures_on_two_instances_are_counted_together_and_both_hold_the_address()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, app) = await server.CreateMigratedDatabaseAsync();
        await using var data = Npgsql.NpgsqlDataSource.Create(app);
        var source = new Prism.Studio.Stores.PostgreSql.StudioDataSource(data);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 9, 1, 0, TimeSpan.Zero));
        var one = new SignInThrottle(new IdentityModuleOptions(), time, source);
        var two = new SignInThrottle(new IdentityModuleOptions(), time, source);
        const string address = "198.51.100.4";

        for (var i = 0; i < 10; i++)
        {
            await one.FailedAsync(address, ct);
            await two.FailedAsync(address, ct);
        }

        (await one.WaitOfAsync(address, ct)).Should().Be(TimeSpan.FromMinutes(1), "the twentieth failure, counted across both, holds the address a minute");
        (await two.WaitOfAsync(address, ct)).Should().Be(TimeSpan.FromMinutes(1));
        (await one.WaitOfAsync("198.51.100.5", ct)).Should().BeNull("another address is free");
        await two.FailedAsync(address, ct);
        (await one.WaitOfAsync(address, ct)).Should().Be(TimeSpan.FromMinutes(2), "the next failure doubles the wait");
        time.Advance(TimeSpan.FromMinutes(3));
        (await one.WaitOfAsync(address, ct)).Should().BeNull("the wait has passed");
        (await one.WaitOfAsync(null, ct)).Should().BeNull();
        await one.FailedAsync(null, ct);
    }
}

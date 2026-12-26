using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

[Trait("Category", "Unit")]
public sealed class UserTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("  Priya.Shah@Example.COM ", "priya.shah@example.com")]
    [InlineData("a@b.co", "a@b.co")]
    public void Email__is_trimmed_and_lower_cased(string given, string normalised) =>
        EmailAddress.Normalise(given).Value.Should().Be(normalised);

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("missing-at.example.com")]
    [InlineData("no-dot@localhost")]
    [InlineData("Name <a@b.co>")]
    public void Email__that_is_not_an_address__is_a_field_error(string given)
    {
        var result = EmailAddress.Normalise(given);

        result.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("email");
    }

    [Fact]
    public void Disable__prevents_sign_in_and_enable_allows_it_again()
    {
        var user = NewUser();

        user.Disable();
        var disabled = user.CanSignIn(_now);
        user.Enable();

        disabled.Should().BeFalse();
        user.CanSignIn(_now).Should().BeTrue();
    }

    [Fact]
    public void SignIn__failures_up_to_the_limit__lock_the_account_for_the_duration()
    {
        var user = NewUser();

        user.RecordFailedSignIn(_now, limit: 2, TimeSpan.FromMinutes(15));
        var afterOne = user.CanSignIn(_now);
        user.RecordFailedSignIn(_now, limit: 2, TimeSpan.FromMinutes(15));

        afterOne.Should().BeTrue();
        user.CanSignIn(_now.AddMinutes(14)).Should().BeFalse();
        user.CanSignIn(_now.AddMinutes(15)).Should().BeTrue();
        user.RecordSignIn(_now.AddMinutes(16));
        user.LockedUntil.Should().BeNull();
        user.LastSignInAt.Should().Be(_now.AddMinutes(16));
    }

    [Fact]
    public void Profile__valid_preferences__are_kept()
    {
        var user = NewUser();

        var result = user.ChangeProfile("Priya S.", "de-DE", "Europe/Berlin", "dark");

        result.IsSuccess.Should().BeTrue();
        user.DisplayName.Should().Be("Priya S.");
        user.Preferences.Should().Be(new UserPreferences("de-DE", "Europe/Berlin", "dark"));
    }

    [Fact]
    public void Profile__an_unknown_locale_time_zone_or_theme__is_refused_field_by_field()
    {
        var user = NewUser();

        var result = user.ChangeProfile(null, "xx-NOWHERE", "Mars/Olympus", "neon");

        result.Error.Should().BeOfType<ValidationError>().Which.Errors.Keys.Should().BeEquivalentTo(["locale", "timeZone", "theme"]);
        user.Preferences.Should().Be(UserPreferences.Default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create__without_a_name__is_a_field_error(string name)
    {
        var result = User.Create(UserId.New(), "a@b.co", name, "hash", isPlatformAdmin: false, _now);

        result.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("displayName");
    }

    [Fact]
    public void Session__slides_with_use_but_never_past_its_absolute_end()
    {
        var session = new UserSession("id", UserId.New(), [], _now, _now.AddHours(8), _now.AddDays(7));

        session.Touch(_now.AddDays(6).AddHours(20), TimeSpan.FromHours(8));

        session.ExpiresAt.Should().Be(_now.AddDays(7));
        session.IsValid(_now.AddDays(7)).Should().BeFalse();
    }

    private static User NewUser() => User.Create(UserId.New(), "priya@example.com", "Priya", "hash", isPlatformAdmin: false, _now).Value;
}

[Trait("Category", "Unit")]
public sealed class PasswordHasherTests
{
    private const string Passphrase = "correct horse battery";

    // The reference implementation of Argon2's own test vector: Argon2id 1.3, 256 KiB, two passes, one lane, the salt "somesalt".
    private const string ReferenceVector = "$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4";
    private const string ReferenceInput = "password";

    // A cost below the current one, so that a test can make a hash cheaply.
    private static readonly Argon2Cost _low = new(1024, 1, 1);

    [Fact]
    public void Hash__is_Argon2id_of_the_current_cost__with_a_random_salt__and_verifies_the_right_password_only()
    {
        var hasher = new Argon2PasswordHasher();

        var hash = hasher.Hash(Passphrase);
        var again = hasher.Hash(Passphrase);

        hash.Should().StartWith("$argon2id$v=19$m=19456,t=2,p=1$", "OWASP's minimum for Argon2id is 19 MiB, two passes and one lane");
        var parts = hash.Split('$');
        Convert.FromBase64String(parts[4] + "==").Should().HaveCount(16, "the salt is 16 random bytes");
        Convert.FromBase64String(parts[5] + "=").Should().HaveCount(32);
        again.Should().NotBe(hash, "each hash has a salt of its own");
        hash.Should().NotContain(Passphrase);
        hasher.Verify(hash, Passphrase).Should().Be(PasswordCheck.Success);
        hasher.Verify(hash, "wrong horse").Should().Be(PasswordCheck.Failed);
    }

    [Fact]
    public void Verify__the_reference_vector__verifies__and_asks_for_a_rehash_as_its_cost_and_salt_are_below_the_current_ones()
    {
        var hasher = new Argon2PasswordHasher();

        hasher.Verify(ReferenceVector, ReferenceInput).Should().Be(PasswordCheck.SuccessRehashNeeded);
        hasher.Verify(ReferenceVector, "Password").Should().Be(PasswordCheck.Failed);
    }

    [Theory]
    [InlineData(PasswordHasherCompatibilityMode.IdentityV3, 210_000)]
    [InlineData(PasswordHasherCompatibilityMode.IdentityV3, 10_000)]
    [InlineData(PasswordHasherCompatibilityMode.IdentityV2, 0)]
    public void Verify__a_PBKDF2_hash_of_the_framework__verifies__and_asks_for_a_rehash(PasswordHasherCompatibilityMode mode, int iterations)
    {
        var options = new PasswordHasherOptions { CompatibilityMode = mode };
        if (iterations > 0)
        {
            options.IterationCount = iterations;
        }

        var pbkdf2 = new PasswordHasher<object>(Options.Create(options)).HashPassword(new object(), Passphrase);
        var hasher = new Argon2PasswordHasher(_low);

        hasher.Verify(pbkdf2, Passphrase).Should().Be(PasswordCheck.SuccessRehashNeeded, "a PBKDF2 hash is replaced with Argon2id at the next sign-in");
        hasher.Verify(pbkdf2, "wrong horse").Should().Be(PasswordCheck.Failed);
    }

    [Theory]
    [InlineData(1024, 2, 1)]
    [InlineData(19 * 1024, 1, 1)]
    [InlineData(1024, 1, 1)]
    public void Verify__an_Argon2id_hash_of_a_lower_cost__asks_for_a_rehash(int memoryKib, int iterations, int parallelism)
    {
        var weak = new Argon2PasswordHasher(new Argon2Cost(memoryKib, iterations, parallelism)).Hash(Passphrase);

        new Argon2PasswordHasher().Verify(weak, Passphrase).Should().Be(PasswordCheck.SuccessRehashNeeded);
        new Argon2PasswordHasher(new Argon2Cost(memoryKib, iterations, parallelism)).Verify(weak, Passphrase).Should().Be(PasswordCheck.Success);
        new Argon2PasswordHasher(new Argon2Cost(512, 1, 1)).Verify(weak, Passphrase).Should().Be(PasswordCheck.Success, "a hash of a higher cost than the hasher's is kept");
        new Argon2PasswordHasher().Verify(weak, "wrong horse").Should().Be(PasswordCheck.Failed);
    }

    [Fact]
    public void Verify__a_cost_of_more_lanes_than_the_hasher_has__is_kept__and_one_of_fewer__is_replaced()
    {
        var twoLanes = new Argon2PasswordHasher(new Argon2Cost(1024, 1, 2)).Hash(Passphrase);

        new Argon2PasswordHasher(_low).Verify(twoLanes, Passphrase).Should().Be(PasswordCheck.Success);
        new Argon2PasswordHasher(new Argon2Cost(1024, 1, 4)).Verify(twoLanes, Passphrase).Should().Be(PasswordCheck.SuccessRehashNeeded);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a hash")]
    [InlineData("$")]
    [InlineData("$argon2id$")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4$")]
    [InlineData("$argon2i$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2d$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=16$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=257,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=3,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHU$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$mf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4=")]
    [InlineData("$argon2id$v=19$t=2,m=256,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=abc,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=-256,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=99999999999,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=4194304,t=2,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=0,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=1000,p=1$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=0$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=64$c29tZXNhbHQ$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$!!!!$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29t$nf65EOgLrQMR/uIPnA4rEsF5h7TKyQwu9U1bMCHGi/4")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$nf65EOgL")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=1$c29tZXNhbHQ$")]
    [InlineData("AQ==")]
    [InlineData("AQAAAAEAACcQAAAAEA")]
    [InlineData("%%%%")]
    public void Verify__a_tampered_or_malformed_hash__fails_without_throwing(string hash)
    {
        var hasher = new Argon2PasswordHasher();

        var check = () => hasher.Verify(hash, ReferenceInput);

        check.Should().NotThrow().Which.Should().Be(PasswordCheck.Failed);
    }

    [Fact]
    public void Policy__short_long_or_the_email__is_refused()
    {
        PasswordPolicy.Check("short", 12, "password").Should().ContainSingle();
        PasswordPolicy.Check(new string('x', 129), 12, "password").Should().ContainSingle();
        PasswordPolicy.Check("priya@example.com", 12, "password", "Priya@Example.com").Should().ContainSingle();
        PasswordPolicy.Check("a long enough passphrase", 12, "password", "priya@example.com").Should().BeEmpty();
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class RegisterUserHandlerTests(PostgresFixture server)
{
    [Fact]
    public async Task Register__open__creates_the_user_and_announces_it_for_its_personal_workspace()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));

        var result = await identity.SendAsync(new RegisterUserCommand("Priya@Example.com", "a long enough passphrase", "Priya"));

        result.Value.Created.Should().NotBeNull();
        (await identity.CountAsync("SELECT count(*) FROM users WHERE email = 'priya@example.com' AND password_hash IS NOT NULL")).Should().Be(1);
        (await identity.CountAsync($"SELECT count(*) FROM outbox_messages WHERE type = '{UserRegistered.EventType}'")).Should().Be(1);
        identity.Email.Sent.Should().ContainSingle(message => message.Subject.Contains("Confirm", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Closed")]
    [InlineData("InvitationOnly")]
    public async Task Register__not_open__is_refused(string mode)
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", mode));

        var result = await identity.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));

        result.Error.Code.Should().Be(IdentityErrorCodes.RegistrationClosed);
        (await identity.CountAsync("SELECT count(*) FROM users")).Should().Be(0);
    }

    [Fact]
    public async Task Register__a_taken_address__answers_as_for_a_new_one_and_tells_the_owner()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));

        var again = await identity.SendAsync(new RegisterUserCommand("PRIYA@example.com", "another long passphrase", "Someone"));

        again.IsSuccess.Should().BeTrue("the answer must not reveal that the address has an account");
        again.Value.Created.Should().BeNull();
        (await identity.CountAsync("SELECT count(*) FROM users")).Should().Be(1);
        identity.Email.Sent.Should().Contain(message => message.Subject.Contains("tried to register", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Register__a_weak_password__is_a_field_error()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));

        var result = await identity.SendAsync(new RegisterUserCommand("priya@example.com", "short", "Priya"));

        result.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("password");
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class SignInHandlerTests(PostgresFixture server)
{
    private const string Password = "a long enough passphrase";

    [Fact]
    public async Task SignIn__right_credentials__signs_in_and_records_it()
    {
        await using var identity = await HarnessWithUserAsync();

        var result = await identity.SendAsync(new SignInCommand(" Priya@Example.com", Password));

        result.Value.Email.Should().Be("priya@example.com");
        (await identity.CountAsync("SELECT count(*) FROM users WHERE last_sign_in_at IS NOT NULL")).Should().Be(1);
    }

    [Fact]
    public async Task SignIn__a_wrong_password_and_an_unknown_address__fail_alike_and_cost_the_same_work()
    {
        await using var identity = await HarnessWithUserAsync();
        var before = identity.Hasher.Verifications;

        var wrong = await identity.SendAsync(new SignInCommand("priya@example.com", "not the password"));
        var afterWrong = identity.Hasher.Verifications;
        var unknown = await identity.SendAsync(new SignInCommand("nobody@example.com", "not the password"));

        wrong.Error.Should().Be(unknown.Error);
        wrong.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
        (afterWrong - before).Should().Be(1);
        (identity.Hasher.Verifications - afterWrong).Should().Be(1, "an unknown address still verifies a hash, so it takes as long");
    }

    [Fact]
    public async Task SignIn__after_the_limit_of_failures__is_locked_even_with_the_right_password_until_the_lockout_ends()
    {
        await using var identity = await HarnessWithUserAsync(("Prism:Rag:Identity:MaximumFailedSignIns", "3"));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await identity.SendAsync(new SignInCommand("priya@example.com", "wrong"));
        }

        var locked = await identity.SendAsync(new SignInCommand("priya@example.com", Password));
        identity.Time.Advance(TimeSpan.FromMinutes(15));
        var later = await identity.SendAsync(new SignInCommand("priya@example.com", Password));

        locked.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
        later.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SignIn__a_disabled_user__is_refused()
    {
        await using var identity = await HarnessWithUserAsync();
        await identity.WithContextAsync(async context =>
        {
            (await context.Users.SingleAsync(TestContext.Current.CancellationToken)).Disable();
            return await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var result = await identity.SendAsync(new SignInCommand("priya@example.com", Password));

        result.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials);
    }

    public static TheoryData<string> OlderHashes => new()
    {
        // A PBKDF2 hash of the framework's hasher at 210,000 iterations, as the platform made before Argon2id (D-R1-08).
        "pbkdf2",

        // An Argon2id hash of a lower cost than the current one.
        "argon2id-low",
    };

    [Theory]
    [MemberData(nameof(OlderHashes))]
    public async Task SignIn__a_hash_of_an_older_kind_or_strength__is_replaced_with_a_current_Argon2id_one(string kind)
    {
        await using var identity = await HarnessWithUserAsync();
        var weak = kind == "pbkdf2"
            ? new PasswordHasher<object>(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 })).HashPassword(new object(), Password)
            : new Argon2PasswordHasher(new Argon2Cost(1024, 1, 1)).Hash(Password);
        await identity.WithContextAsync(async context =>
        {
            (await context.Users.SingleAsync(TestContext.Current.CancellationToken)).SetPasswordHash(weak);
            return await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var signedIn = await identity.SendAsync(new SignInCommand("priya@example.com", Password));

        signedIn.IsSuccess.Should().BeTrue();
        var stored = await identity.WithContextAsync(context => context.Users.Select(user => user.PasswordHash).SingleAsync(TestContext.Current.CancellationToken));
        stored.Should().NotBe(weak).And.StartWith("$argon2id$v=19$m=19456,t=2,p=1$");
        new Argon2PasswordHasher().Verify(stored!, Password).Should().Be(PasswordCheck.Success);
    }

    private async Task<IdentityHarness> HarnessWithUserAsync(params (string Key, string? Value)[] settings)
    {
        var identity = await IdentityHarness.CreateAsync(server, [("Prism:Rag:Identity:Registration", "Open"), .. settings]);
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"));
        await identity.SendAsync(new ConfirmEmailCommand(identity.Email.LastToken));
        return identity;
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class PasswordResetTests(PostgresFixture server)
{
    [Fact]
    public async Task Reset__the_token_works_once_and_ends_every_session()
    {
        await using var identity = await HarnessWithUserAsync();
        var user = await identity.WithContextAsync(context => context.Users.Select(candidate => candidate.Id).SingleAsync(TestContext.Current.CancellationToken));
        await identity.WithContextAsync(async context =>
        {
            context.Sessions.Add(new UserSession("session-1", user, [], identity.Time.GetUtcNow(), identity.Time.GetUtcNow().AddHours(8), identity.Time.GetUtcNow().AddDays(7)));
            return await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        await identity.SendAsync(new RequestPasswordResetCommand("priya@example.com"));
        var token = identity.Email.LastToken;

        var first = await identity.SendAsync(new ResetPasswordCommand(token, "a brand new passphrase"));
        var second = await identity.SendAsync(new ResetPasswordCommand(token, "yet another passphrase"));
        var signIn = await identity.SendAsync(new SignInCommand("priya@example.com", "a brand new passphrase"));

        first.IsSuccess.Should().BeTrue();
        second.Error.Code.Should().Be(IdentityErrorCodes.TokenInvalid);
        signIn.IsSuccess.Should().BeTrue();
        (await identity.CountAsync("SELECT count(*) FROM user_sessions WHERE revoked_at IS NULL")).Should().Be(0);
        (await identity.CountAsync("SELECT count(*) FROM user_tokens WHERE purpose = 'PasswordReset' AND used_at IS NOT NULL")).Should().Be(1);
    }

    [Fact]
    public async Task Reset__an_expired_token__is_refused()
    {
        await using var identity = await HarnessWithUserAsync();
        await identity.SendAsync(new RequestPasswordResetCommand("priya@example.com"));
        identity.Time.Advance(TimeSpan.FromMinutes(61));

        var result = await identity.SendAsync(new ResetPasswordCommand(identity.Email.LastToken, "a brand new passphrase"));

        result.Error.Code.Should().Be(IdentityErrorCodes.TokenInvalid);
    }

    [Fact]
    public async Task Request__for_an_unknown_address__succeeds_without_sending()
    {
        await using var identity = await HarnessWithUserAsync();
        var sent = identity.Email.Sent.Count;

        var result = await identity.SendAsync(new RequestPasswordResetCommand("nobody@example.com"));
        var malformed = await identity.SendAsync(new RequestPasswordResetCommand("not an address"));

        result.IsSuccess.Should().BeTrue();
        malformed.IsSuccess.Should().BeTrue();
        identity.Email.Sent.Should().HaveCount(sent);
    }

    [Fact]
    public async Task Confirm__the_emailed_token__confirms_the_address_once()
    {
        await using var identity = await HarnessWithUserAsync(confirmed: false);
        var token = identity.Email.LastToken;

        var first = await identity.SendAsync(new ConfirmEmailCommand(token));
        var second = await identity.SendAsync(new ConfirmEmailCommand(token));

        first.IsSuccess.Should().BeTrue();
        second.Error.Code.Should().Be(IdentityErrorCodes.TokenInvalid);
        (await identity.CountAsync("SELECT count(*) FROM users WHERE email_confirmed")).Should().Be(1);
        (await identity.SendAsync(new ConfirmEmailCommand(""))).Error.Code.Should().Be(IdentityErrorCodes.TokenInvalid);
    }

    [Fact]
    public async Task ChangePassword__needs_the_current_one()
    {
        await using var identity = await HarnessWithUserAsync();
        var user = await identity.WithContextAsync(context => context.Users.Select(candidate => candidate.Id).SingleAsync(TestContext.Current.CancellationToken));

        var wrong = await identity.SendAsync(new ChangePasswordCommand(user, "not it", "a brand new passphrase"));
        var right = await identity.SendAsync(new ChangePasswordCommand(user, "a long enough passphrase", "a brand new passphrase"));
        var missing = await identity.SendAsync(new ChangePasswordCommand(UserId.New(), "x", "a brand new passphrase"));

        wrong.Error.Code.Should().Be(IdentityErrorCodes.PasswordMismatch);
        right.IsSuccess.Should().BeTrue();
        missing.Error.Code.Should().Be(IdentityErrorCodes.UserNotFound);
        (await identity.SendAsync(new SignInCommand("priya@example.com", "a brand new passphrase"))).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Profile__is_read_and_changed()
    {
        await using var identity = await HarnessWithUserAsync();
        var user = await identity.WithContextAsync(context => context.Users.Select(candidate => candidate.Id).SingleAsync(TestContext.Current.CancellationToken));

        var changed = await identity.SendAsync(new UpdateProfileCommand(user, new UpdateProfileRequest(Theme: "dark", Locale: "fr-FR")));
        var refused = await identity.SendAsync(new UpdateProfileCommand(user, new UpdateProfileRequest(TimeZone: "Nowhere")));
        var read = await identity.QueryAsync(new GetProfileQuery(user));

        changed.Value.Theme.Should().Be("dark");
        refused.Error.Should().BeOfType<ValidationError>();
        read.Value.Should().Be(changed.Value);
        (await identity.QueryAsync(new GetProfileQuery(UserId.New()))).Error.Code.Should().Be(IdentityErrorCodes.UserNotFound);
        (await identity.SendAsync(new UpdateProfileCommand(UserId.New(), new UpdateProfileRequest()))).Error.Code.Should().Be(IdentityErrorCodes.UserNotFound);
    }

    // The address is confirmed unless asked not to, since an installation that sends email signs in confirmed addresses only.
    private async Task<IdentityHarness> HarnessWithUserAsync(bool confirmed = true)
    {
        var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));
        if (confirmed)
        {
            await identity.SendAsync(new ConfirmEmailCommand(identity.Email.LastToken));
        }

        return identity;
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class BootstrapHandlerTests(PostgresFixture server)
{
    [Fact]
    public async Task Bootstrap__on_an_empty_database_with_the_code__creates_the_platform_administrator_once()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:BootstrapCode", "fixed-bootstrap-code"));
        await identity.Services.GetRequiredService<BootstrapCode>().StartAsync(TestContext.Current.CancellationToken);

        var result = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "admin@example.com", "a long enough passphrase", "Admin"));
        var again = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "other@example.com", "a long enough passphrase", "Other"));

        result.IsSuccess.Should().BeTrue();
        again.Error.Code.Should().Be(IdentityErrorCodes.BootstrapUnavailable);
        (await identity.CountAsync("SELECT count(*) FROM users WHERE is_platform_admin AND email_confirmed")).Should().Be(1);
        (await identity.CountAsync($"SELECT count(*) FROM outbox_messages WHERE type = '{UserRegistered.EventType}'")).Should().Be(1, "the personal workspace follows from the event");
    }

    [Fact]
    public async Task Bootstrap__with_a_wrong_code__is_refused_and_the_code_still_works()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:BootstrapCode", "fixed-bootstrap-code"));
        await identity.Services.GetRequiredService<BootstrapCode>().StartAsync(TestContext.Current.CancellationToken);

        var wrong = await identity.SendAsync(new BootstrapCommand("guessed", "admin@example.com", "a long enough passphrase", "Admin"));
        var right = await identity.SendAsync(new BootstrapCommand("fixed-bootstrap-code", "admin@example.com", "a long enough passphrase", "Admin"));

        wrong.Error.Code.Should().Be(IdentityErrorCodes.BootstrapCodeInvalid);
        right.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Bootstrap__before_the_host_made_a_code__is_refused()
    {
        await using var identity = await IdentityHarness.CreateAsync(server);

        var result = await identity.SendAsync(new BootstrapCommand("anything", "admin@example.com", "a long enough passphrase", "Admin"));

        result.Error.Code.Should().Be(IdentityErrorCodes.BootstrapCodeInvalid);
    }

    [Fact]
    public async Task Code__is_made_and_logged_only_while_no_user_exists()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));
        var logs = new ListLogger();
        var first = new BootstrapCode(identity.Services.GetRequiredService<IServiceScopeFactory>(), identity.Services.GetRequiredService<IdentityModuleOptions>(), logs);
        await first.StartAsync(TestContext.Current.CancellationToken);
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));
        var second = new BootstrapCode(identity.Services.GetRequiredService<IServiceScopeFactory>(), identity.Services.GetRequiredService<IdentityModuleOptions>(), logs);
        await second.StartAsync(TestContext.Current.CancellationToken);
        await first.StopAsync(TestContext.Current.CancellationToken);

        logs.Messages.Should().ContainSingle().Which.Should().Contain("bootstrap code");
        second.TryConsume("anything").Should().BeFalse();
    }

    private sealed class ListLogger : ILogger<BootstrapCode>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class SessionServiceTests(PostgresFixture server)
{
    [Fact]
    public async Task Session__slides_with_use_and_ends_when_unused_for_the_sliding_time()
    {
        await using var identity = await HarnessWithUserAsync();
        var store = identity.Services.GetRequiredService<SessionStore>();
        var key = await store.StoreAsync(await TicketAsync(identity), TestContext.Current.CancellationToken);

        identity.Time.Advance(TimeSpan.FromHours(7));
        var used = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        identity.Time.Advance(TimeSpan.FromHours(7));
        var usedAgain = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        identity.Time.Advance(TimeSpan.FromHours(9));
        var unused = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);

        used.Should().NotBeNull();
        usedAgain.Should().NotBeNull("each use moved the end eight hours on");
        unused.Should().BeNull("nine hours passed without use");
    }

    [Fact]
    public async Task Session__ends_at_its_absolute_end_however_it_is_used()
    {
        await using var identity = await HarnessWithUserAsync();
        var store = identity.Services.GetRequiredService<SessionStore>();
        var key = await store.StoreAsync(await TicketAsync(identity), TestContext.Current.CancellationToken);

        AuthenticationTicket? last = null;
        for (var hour = 0; hour < 7 * 24; hour += 6)
        {
            identity.Time.Advance(TimeSpan.FromHours(6));
            last = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        }

        last.Should().BeNull("seven days have passed since sign-in");
    }

    [Fact]
    public async Task Session__revoked__is_not_found_and_its_record_stays()
    {
        await using var identity = await HarnessWithUserAsync();
        var store = identity.Services.GetRequiredService<SessionStore>();
        var ticket = await TicketAsync(identity);
        var key = await store.StoreAsync(ticket, TestContext.Current.CancellationToken);
        await store.RenewAsync(key, ticket, TestContext.Current.CancellationToken);

        await store.RemoveAsync(key, TestContext.Current.CancellationToken);

        (await store.RetrieveAsync(key, TestContext.Current.CancellationToken)).Should().BeNull();
        (await identity.CountAsync("SELECT count(*) FROM user_sessions WHERE revoked_at IS NOT NULL")).Should().Be(1);
        (await identity.CountAsync($"SELECT count(*) FROM user_sessions WHERE id = '{key}'")).Should().Be(0, "the table holds the key's hash, not the key");
        await store.RemoveAsync("unknown-key", TestContext.Current.CancellationToken);
        await store.RenewAsync("unknown-key", ticket, TestContext.Current.CancellationToken);
    }

    // WP-10.4 found concurrent requests of one session failing with a 500: both read the session, both renewed its
    // sliding end, and the second save met the row version the first had changed. The gate holds one request's save
    // until the other's is done, which is that interleaving every time.
    [Fact]
    public async Task Session__renewed_by_two_requests_at_once__answers_both_and_is_renewed_once()
    {
        var gate = new SaveGate();
        await using var identity = await HarnessWithUserAsync(gate: gate);
        var store = identity.Services.GetRequiredService<SessionStore>();
        var key = await store.StoreAsync(await TicketAsync(identity), TestContext.Current.CancellationToken);
        identity.Time.Advance(TimeSpan.FromHours(1));
        var savedBefore = gate.Saved;

        var hold = gate.HoldNext();
        var first = store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        await hold.Reached;
        var second = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        hold.Release();
        var firstTicket = await first;

        firstTicket.Should().NotBeNull("the other request renewed the session; losing that race is not an error");
        second.Should().NotBeNull();
        (gate.Saved - savedBefore).Should().Be(1, "one request renews the session, the other finds it renewed");
        (await identity.CountAsync("SELECT count(*) FROM user_sessions WHERE expires_at = timestamptz '2026-11-26 18:00:00+00'")).Should().Be(1, "the end slid eight hours from the renewal");
    }

    [Fact]
    public async Task Session__revoked_while_a_request_renews_it__stays_revoked()
    {
        var gate = new SaveGate();
        await using var identity = await HarnessWithUserAsync(gate: gate);
        var store = identity.Services.GetRequiredService<SessionStore>();
        var key = await store.StoreAsync(await TicketAsync(identity), TestContext.Current.CancellationToken);
        identity.Time.Advance(TimeSpan.FromHours(1));

        var hold = gate.HoldNext();
        var signOut = store.RemoveAsync(key, TestContext.Current.CancellationToken);
        await hold.Reached;
        var used = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        hold.Release();
        await signOut;

        used.Should().NotBeNull("the request came before the sign-out was saved");
        (await store.RetrieveAsync(key, TestContext.Current.CancellationToken)).Should().BeNull("a sign-out that met a renewal is not lost");
        (await identity.CountAsync("SELECT count(*) FROM user_sessions WHERE revoked_at IS NOT NULL")).Should().Be(1);
    }

    [Fact]
    public async Task Session__renewed_by_a_request_while_another_renews_its_ticket__keeps_the_new_ticket()
    {
        var gate = new SaveGate();
        await using var identity = await HarnessWithUserAsync(gate: gate);
        var store = identity.Services.GetRequiredService<SessionStore>();
        var key = await store.StoreAsync(await TicketAsync(identity), TestContext.Current.CancellationToken);
        identity.Time.Advance(TimeSpan.FromHours(5));
        var renewed = await TicketAsync(identity);
        renewed.Properties.Items["renewal"] = "second";

        var hold = gate.HoldNext();
        var renewal = store.RenewAsync(key, renewed, TestContext.Current.CancellationToken);
        await hold.Reached;
        var used = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        hold.Release();
        await renewal;

        used.Should().NotBeNull();
        var ticket = await store.RetrieveAsync(key, TestContext.Current.CancellationToken);
        ticket!.Properties.Items.Should().ContainKey("renewal").WhoseValue.Should().Be("second", "the cookie handler's renewed ticket is kept though a request touched the session meanwhile");
    }

    private static async Task<AuthenticationTicket> TicketAsync(IdentityHarness identity)
    {
        var user = await identity.WithContextAsync(context => context.Users.Select(candidate => candidate.Id).SingleAsync(TestContext.Current.CancellationToken));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PrismRagClaimTypes.UserId, user.ToString())], SessionCookie.Scheme));
        return new AuthenticationTicket(principal, SessionCookie.Scheme);
    }

    // The address is confirmed unless asked not to, since an installation that sends email signs in confirmed addresses only.
    private async Task<IdentityHarness> HarnessWithUserAsync(bool confirmed = true, SaveGate? gate = null)
    {
        var identity = gate is null
            ? await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"))
            : await IdentityHarness.ForDatabaseAsync(await IdentityHarness.MigratedDatabaseAsync(server), services => services.AddSingleton<PrismRag.Infrastructure.Persistence.IModuleInterceptor<IdentityDbContext>>(gate), ("Prism:Rag:Identity:Registration", "Open"));
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));
        if (confirmed)
        {
            await identity.SendAsync(new ConfirmEmailCommand(identity.Email.LastToken));
        }

        return identity;
    }
}

/// <summary>
/// The confirmation of an address (FR-ID-004, WP-9.1): when the installation sends email, an account signs in only once
/// its address is confirmed, a new link can be asked for without learning whether the account exists, and without email
/// nothing is asked.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class EmailConfirmationTests(PostgresFixture server)
{
    private const string Password = "a long enough passphrase";

    [Fact]
    public async Task SignIn__with_an_unconfirmed_address__is_refused_until_the_link_of_a_new_email_confirms_it()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"));

        var early = await identity.SendAsync(new SignInCommand("priya@example.com", Password));
        var wrong = await identity.SendAsync(new SignInCommand("priya@example.com", "not the passphrase"));
        var sent = identity.Email.Sent.Count;
        var resent = await identity.SendAsync(new ResendConfirmationCommand("PRIYA@example.com"));
        var unknown = await identity.SendAsync(new ResendConfirmationCommand("nobody@example.com"));
        var afterResend = identity.Email.Sent.Count;
        await identity.SendAsync(new ConfirmEmailCommand(identity.Email.LastToken));
        var confirmed = await identity.SendAsync(new SignInCommand("priya@example.com", Password));
        var again = await identity.SendAsync(new ResendConfirmationCommand("priya@example.com"));

        early.Error.Code.Should().Be(IdentityErrorCodes.EmailUnconfirmed);
        wrong.Error.Code.Should().Be(IdentityErrorCodes.InvalidCredentials, "only the right password learns that the address waits for confirmation");
        (resent.IsSuccess, unknown.IsSuccess, again.IsSuccess).Should().Be((true, true, true));
        afterResend.Should().Be(sent + 1, "the unknown address is answered alike but sent nothing");
        identity.Email.Sent.Count.Should().Be(afterResend, "a confirmed address is sent no more links");
        confirmed.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SignIn__without_email__needs_no_confirmation()
    {
        await using var identity = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));
        identity.Email.Configured = false;
        await identity.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"));

        var signedIn = await identity.SendAsync(new SignInCommand("priya@example.com", Password));
        var resent = await identity.SendAsync(new ResendConfirmationCommand("priya@example.com"));

        signedIn.IsSuccess.Should().BeTrue();
        resent.IsSuccess.Should().BeTrue();
        identity.Email.Sent.Should().BeEmpty();
    }
}

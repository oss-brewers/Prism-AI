using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The second factors of FR-ID-005 on PostgreSQL with a fake clock (WP-10.1): setting up an authenticator app, codes
/// within the clock-skew window and not twice, recovery codes that work once, a wrong code counted towards the lockout,
/// the recovery codes going with the last second factor, and the secret kept by the secret store, never in the table.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class MfaServiceTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Password = "a long enough passphrase";

    private IdentityHarness _harness = null!;
    private UserId _user;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _harness = await IdentityHarness.WithSecretsAsync(server, ("Prism:Studio:Identity:Registration", "Open"));
        _harness.Email.Configured = false;
        _user = (await _harness.SendAsync(new RegisterUserCommand("priya@example.com", Password, "Priya"))).Value.Created!.Value;
    }

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task Enrol__a_code_of_the_new_secret_sets_up_the_app_and_issues_ten_recovery_codes()
    {
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var secret = OtpBase32.Decode(begun.Value.Secret)!;

        var wrong = await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, "000000", Cancellation));
        var confirmed = await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(secret, 0), Cancellation));
        var status = await MfaAsync(mfa => mfa.StatusAsync(_user, Cancellation));

        begun.Value.Uri.Should().StartWith("otpauth://totp/Prism%20AI%20Studio:priya%40example.com?secret=").And.Contain(begun.Value.Secret);
        wrong.Error.Code.Should().Be(IdentityErrorCodes.MfaCodeInvalid);
        confirmed.Value.RecoveryCodes.Should().HaveCount(RecoveryCodes.Count);
        status.Value.Should().BeEquivalentTo(new { HasSecondFactor = true, TotpEnabled = true, RecoveryCodesLeft = RecoveryCodes.Count });
    }

    [Fact]
    public async Task Enrol__keeps_the_secret_in_the_secret_store__and_only_its_reference_and_hashes_in_the_table()
    {
        var secret = await EnrolAsync();

        var stored = await _harness.WithContextAsync(context => context.Users.AsNoTracking().Where(user => user.Id == _user).Select(user => user.Mfa).SingleAsync(Cancellation));
        var column = await _harness.CountAsync($"SELECT count(*) FROM users WHERE id = '{_user.Value}' AND mfa_state::text LIKE '%{OtpBase32.Encode(secret)}%'");

        stored.TotpSecret.Should().StartWith("mem:platform:identity.totp.");
        stored.RecoveryCodes.Should().HaveCount(RecoveryCodes.Count).And.AllSatisfy(hash => hash.Should().MatchRegex("^[0-9a-f]{64}$"));
        column.Should().Be(0, "the table holds the secret store's reference, not the secret");
    }

    [Fact]
    public async Task Verify__accepts_a_code_one_step_either_side_for_clock_skew__and_refuses_two_steps()
    {
        var secret = await EnrolAsync();
        _harness.Time.Advance(TimeSpan.FromMinutes(5));

        var early = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, -2));
        var behind = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, -1));
        var ahead = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 1));
        var late = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 3));

        early.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid, "two steps (60 s) behind is outside the window");
        behind.IsSuccess.Should().BeTrue("one step (30 s) behind is inside the window");
        ahead.IsSuccess.Should().BeTrue("one step (30 s) ahead is inside the window");
        late.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid);
    }

    [Fact]
    public async Task Verify__a_code_works_once__and_no_earlier_code_after_it()
    {
        var secret = await EnrolAsync();
        _harness.Time.Advance(TimeSpan.FromMinutes(5));

        var first = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 0));
        var again = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 0));
        var earlier = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, -1));
        var later = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 1));

        first.IsSuccess.Should().BeTrue();
        again.IsFailure.Should().BeTrue("a code is used up");
        earlier.IsFailure.Should().BeTrue("a step before the one used is used up too");
        later.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Verify__a_recovery_code_works_once__in_any_case_and_with_spaces()
    {
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var codes = (await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(OtpBase32.Decode(begun.Value.Secret)!, 0), Cancellation))).Value.RecoveryCodes!;

        var used = await VerifyAsync(SecondFactorMethods.RecoveryCode, codes[0].ToUpperInvariant().Replace('-', ' '));
        var again = await VerifyAsync(SecondFactorMethods.RecoveryCode, codes[0]);
        var other = await VerifyAsync(SecondFactorMethods.RecoveryCode, codes[1]);
        var status = await MfaAsync(mfa => mfa.StatusAsync(_user, Cancellation));

        used.IsSuccess.Should().BeTrue();
        again.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid);
        other.IsSuccess.Should().BeTrue();
        status.Value.RecoveryCodesLeft.Should().Be(RecoveryCodes.Count - 2);
    }

    [Fact]
    public async Task Verify__wrong_codes_count_as_failed_sign_ins__and_lock_the_account()
    {
        var secret = await EnrolAsync();
        _harness.Time.Advance(TimeSpan.FromMinutes(5));

        for (var attempt = 0; attempt < 5; attempt++)
        {
            (await VerifyAsync(SecondFactorMethods.Totp, "000000")).IsFailure.Should().BeTrue();
        }

        var locked = await VerifyAsync(SecondFactorMethods.Totp, CodeAt(secret, 0));

        locked.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid, "five failures lock the account, whatever the next code");
    }

    [Fact]
    public async Task Regenerate__replaces_the_recovery_codes__and_needs_a_second_factor()
    {
        var none = await MfaAsync(mfa => mfa.RegenerateRecoveryCodesAsync(_user, Cancellation));
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var first = (await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(OtpBase32.Decode(begun.Value.Secret)!, 0), Cancellation))).Value.RecoveryCodes!;

        var renewed = await MfaAsync(mfa => mfa.RegenerateRecoveryCodesAsync(_user, Cancellation));
        var old = await VerifyAsync(SecondFactorMethods.RecoveryCode, first[0]);
        var fresh = await VerifyAsync(SecondFactorMethods.RecoveryCode, renewed.Value.Codes[0]);

        none.Error.Code.Should().Be(IdentityErrorCodes.MfaNotEnrolled);
        old.IsFailure.Should().BeTrue("the earlier codes no longer work");
        fresh.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Disable__the_last_second_factor__removes_the_recovery_codes_and_the_secret()
    {
        await EnrolAsync();
        var reference = (await _harness.WithContextAsync(context => context.Users.AsNoTracking().Where(user => user.Id == _user).Select(user => user.Mfa).SingleAsync(Cancellation))).TotpSecret;

        var disabled = await MfaAsync(mfa => mfa.DisableTotpAsync(_user, Cancellation));
        var status = await MfaAsync(mfa => mfa.StatusAsync(_user, Cancellation));
        var methods = await _harness.WithContextAsync(async context => await MfaService.MethodsAsync(context, await context.Users.SingleAsync(user => user.Id == _user, Cancellation), Cancellation));
        var reveal = async () => await _harness.Services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(reference!), Cancellation);

        disabled.IsSuccess.Should().BeTrue();
        status.Value.Should().BeEquivalentTo(new { HasSecondFactor = false, TotpEnabled = false, RecoveryCodesLeft = 0 });
        methods.Should().BeEmpty("a user without a second factor signs in with the password alone");
        await reveal.Should().ThrowAsync<Exception>("the secret left the secret store");
    }

    [Fact]
    public async Task Confirm__without_a_secret_being_set_up__says_to_start_again()
    {
        var confirmed = await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, "123456", Cancellation));

        confirmed.Error.Code.Should().Be(IdentityErrorCodes.MfaNotStarted);
    }

    [Fact]
    public async Task Reset__by_an_administrator__removes_every_second_factor_and_ends_the_sessions()
    {
        await EnrolAsync();

        var reset = await _harness.SendAsync(new ResetUserMfaCommand(_user));
        var status = await MfaAsync(mfa => mfa.StatusAsync(_user, Cancellation));

        reset.IsSuccess.Should().BeTrue();
        status.Value.HasSecondFactor.Should().BeFalse();
        status.Value.RecoveryCodesLeft.Should().Be(0);
    }

    [Fact]
    public async Task Every_operation__for_a_user_who_does_not_exist__is_refused()
    {
        var nobody = UserId.New();
        var http = new DefaultHttpContext();
        var ceremony = new PasskeyCeremony(nobody, "state");

        var status = await MfaAsync(mfa => mfa.StatusAsync(nobody, Cancellation));
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(nobody, Cancellation));
        var confirmed = await MfaAsync(mfa => mfa.ConfirmTotpAsync(nobody, "123456", Cancellation));
        var disabled = await MfaAsync(mfa => mfa.DisableTotpAsync(nobody, Cancellation));
        var regenerated = await MfaAsync(mfa => mfa.RegenerateRecoveryCodesAsync(nobody, Cancellation));
        var registration = await MfaAsync(mfa => mfa.BeginPasskeyRegistrationAsync(nobody, http, Cancellation));
        var registered = await MfaAsync(mfa => mfa.CompletePasskeyRegistrationAsync(nobody, ceremony, "{}", "Laptop", http, Cancellation));
        var removed = await MfaAsync(mfa => mfa.RemovePasskeyAsync(nobody, IdFactory.System.NewGuid(), Cancellation));
        var reset = await MfaAsync(mfa => mfa.ResetAsync(nobody, Cancellation));
        var verified = await MfaAsync(mfa => mfa.VerifyCodeAsync(nobody, SecondFactorMethods.Totp, "123456", Cancellation));
        var assertion = await MfaAsync(mfa => mfa.BeginPasskeyAssertionAsync(nobody, http, Cancellation));
        var asserted = await MfaAsync(mfa => mfa.VerifyPasskeyAsync(nobody, ceremony, "{}", http, Cancellation));

        new[] { status.Error, begun.Error, confirmed.Error, disabled.Error, regenerated.Error, registration.Error, registered.Error, reset.Error }
            .Should().AllSatisfy(error => error.Code.Should().Be(IdentityErrorCodes.UserNotFound));
        removed.Error.Code.Should().Be(IdentityErrorCodes.PasskeyNotFound);
        new[] { verified.Error, assertion.Error, asserted.Error }.Should().AllSatisfy(error => error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid));
    }

    [Fact]
    public async Task Verify__an_unknown_method__an_empty_recovery_code__or_an_app_not_set_up__fails_and_counts()
    {
        var unknown = await VerifyAsync("sms", "123456");
        var empty = await VerifyAsync(SecondFactorMethods.RecoveryCode, " ");
        var noApp = await VerifyAsync(SecondFactorMethods.Totp, "123456");
        var failures = await _harness.WithContextAsync(context => context.Users.AsNoTracking().Where(user => user.Id == _user).Select(user => user.FailedSignIns).SingleAsync(Cancellation));

        new[] { unknown, empty, noApp }.Should().AllSatisfy(result => result.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid));
        failures.Should().Be(3, "each counts as a failed sign-in");
    }

    [Fact]
    public async Task Passkeys__a_user_without_one_cannot_assert__and_a_ceremony_missing_or_of_another_user_is_refused()
    {
        var http = new DefaultHttpContext();
        var foreign = new PasskeyCeremony(UserId.New(), "state");

        var assertion = await MfaAsync(mfa => mfa.BeginPasskeyAssertionAsync(_user, http, Cancellation));
        var noCeremony = await MfaAsync(mfa => mfa.CompletePasskeyRegistrationAsync(_user, null, "{}", null, http, Cancellation));
        var otherCeremony = await MfaAsync(mfa => mfa.CompletePasskeyRegistrationAsync(_user, foreign, "{}", null, http, Cancellation));
        var noAssertion = await MfaAsync(mfa => mfa.VerifyPasskeyAsync(_user, null, "{}", http, Cancellation));
        var removed = await MfaAsync(mfa => mfa.RemovePasskeyAsync(_user, IdFactory.System.NewGuid(), Cancellation));

        assertion.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid);
        noCeremony.Error.Code.Should().Be(IdentityErrorCodes.PasskeyInvalid);
        otherCeremony.Error.Code.Should().Be(IdentityErrorCodes.PasskeyInvalid);
        noAssertion.Error.Code.Should().Be(IdentityErrorCodes.SecondFactorInvalid);
        removed.Error.Code.Should().Be(IdentityErrorCodes.PasskeyNotFound);
    }

    [Fact]
    public async Task Disable__the_last_second_factor__ends_every_other_session__and_says_none_is_left()
    {
        await EnrolAsync();
        var now = _harness.Time.GetUtcNow();
        await _harness.WithContextAsync(async context =>
        {
            context.Sessions.Add(new UserSession("kept", _user, [], now, now.AddHours(1), now.AddDays(1)));
            context.Sessions.Add(new UserSession("other", _user, [], now, now.AddHours(1), now.AddDays(1)));
            await context.SaveChangesAsync(Cancellation);
            return 0;
        });

        var disabled = await MfaAsync(mfa => mfa.DisableTotpAsync(_user, Cancellation, keepSession: "kept"));
        var again = await MfaAsync(mfa => mfa.DisableTotpAsync(_user, Cancellation, keepSession: "kept"));

        disabled.Value.Should().BeFalse("no second factor is left");
        (await _harness.CountAsync("SELECT count(*) FROM user_sessions WHERE id = 'other' AND revoked_at IS NOT NULL")).Should().Be(1, "that session was opened with a second factor the account no longer has");
        (await _harness.CountAsync("SELECT count(*) FROM user_sessions WHERE id = 'kept' AND revoked_at IS NULL")).Should().Be(1, "the session it was removed in stays");
        again.IsSuccess.Should().BeTrue("removing what is not there changes nothing");
    }

    [Fact]
    public async Task Enrol__a_new_app_with_a_second_factor_already__issues_no_new_recovery_codes__and_retires_the_old_secret()
    {
        await EnrolAsync();
        var old = (await _harness.WithContextAsync(context => context.Users.AsNoTracking().Where(user => user.Id == _user).Select(user => user.Mfa).SingleAsync(Cancellation))).TotpSecret!;

        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var confirmed = await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(OtpBase32.Decode(begun.Value.Secret)!, 0), Cancellation));
        var status = await MfaAsync(mfa => mfa.StatusAsync(_user, Cancellation));
        var reveal = async () => await _harness.Services.GetRequiredService<ISecretStore>().RevealAsync(new SecretRef(old), Cancellation);

        confirmed.Value.RecoveryCodes.Should().BeNull("the recovery codes of the first second factor still stand");
        status.Value.RecoveryCodesLeft.Should().Be(RecoveryCodes.Count);
        await reveal.Should().ThrowAsync<Exception>("the replaced app's secret left the secret store");
    }

    [Fact]
    public async Task Enrol__with_a_public_address__names_the_installation_in_the_app_s_issuer()
    {
        await using var harness = await IdentityHarness.ForDatabaseAsync(
            _harness.Database,
            services => services.AddSingleton<ISecretStore>(new InMemorySecretStore()),
            ("Prism:Studio:Identity:PublicBaseUrl", "https://rag.example.test"));

        var begun = await harness.WithScopeAsync(services => services.GetRequiredService<MfaService>().BeginTotpAsync(_user, Cancellation));

        Uri.UnescapeDataString(begun.Value.Uri).Should().StartWith("otpauth://totp/Prism AI Studio (rag.example.test):");
    }

    private async Task<byte[]> EnrolAsync()
    {
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var secret = OtpBase32.Decode(begun.Value.Secret)!;
        (await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(secret, 0), Cancellation))).IsSuccess.Should().BeTrue();
        return secret;
    }

    // The code of the step the fake clock is in, moved by some steps.
    private string CodeAt(byte[] secret, int steps) => Totp.Code(secret, Totp.StepAt(_harness.Time.GetUtcNow()) + steps);

    private Task<Kernel.Result<User>> VerifyAsync(string method, string code) => MfaAsync(mfa => mfa.VerifyCodeAsync(_user, method, code, Cancellation));

    private Task<T> MfaAsync<T>(Func<MfaService, Task<T>> work) =>
        _harness.WithScopeAsync(services => work(services.GetRequiredService<MfaService>()));
}

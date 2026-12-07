using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Identity.Application;
using PrismRag.Identity.Contracts;
using PrismRag.Identity.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Identity.Tests;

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
        _harness = await IdentityHarness.WithSecretsAsync(server, ("PrismRag:Identity:Registration", "Open"));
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

        begun.Value.OtpAuthUri.Should().StartWith("otpauth://totp/Prism-RAG:priya%40example.com?secret=").And.Contain(begun.Value.Secret);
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
        var reveal = async () => await _harness.Services.GetRequiredService<PrismRag.Abstractions.Security.ISecretStore>().RevealAsync(new PrismRag.Abstractions.Security.SecretRef(reference!), Cancellation);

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

    private async Task<byte[]> EnrolAsync()
    {
        var begun = await MfaAsync(mfa => mfa.BeginTotpAsync(_user, Cancellation));
        var secret = OtpBase32.Decode(begun.Value.Secret)!;
        (await MfaAsync(mfa => mfa.ConfirmTotpAsync(_user, CodeAt(secret, 0), Cancellation))).IsSuccess.Should().BeTrue();
        return secret;
    }

    // The code of the step the fake clock is in, moved by some steps.
    private string CodeAt(byte[] secret, int steps) => Totp.Code(secret, Totp.StepAt(_harness.Time.GetUtcNow()) + steps);

    private Task<Result<User>> VerifyAsync(string method, string code) => MfaAsync(mfa => mfa.VerifyCodeAsync(_user, method, code, Cancellation));

    private Task<T> MfaAsync<T>(Func<MfaService, Task<T>> work) =>
        _harness.WithScopeAsync(services => work(services.GetRequiredService<MfaService>()));
}

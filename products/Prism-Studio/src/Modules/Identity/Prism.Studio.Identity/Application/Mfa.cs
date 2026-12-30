using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using Prism.Studio.Infrastructure.Persistence;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Application;

using Error = Prism.Studio.Kernel.Error;
using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>A passkey as its owner sees it.</summary>
/// <param name="Id">The passkey's id.</param>
/// <param name="Name">The name given to it.</param>
/// <param name="CreatedAt">When it was registered.</param>
/// <param name="LastUsedAt">When it last signed the user in.</param>
internal sealed record PasskeyResponse(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

/// <summary>The signed-in user's second factors (FR-ID-005).</summary>
/// <param name="HasSecondFactor">Whether the user has any second factor: an authenticator app or a passkey.</param>
/// <param name="TotpEnabled">Whether an authenticator app is set up.</param>
/// <param name="RecoveryCodesLeft">How many recovery codes are not used yet.</param>
/// <param name="Passkeys">The passkeys.</param>
internal sealed record MfaStatusResponse(bool HasSecondFactor, bool TotpEnabled, int RecoveryCodesLeft, IReadOnlyList<PasskeyResponse> Passkeys);

/// <summary>An authenticator app being set up: its secret, to type in, and the URI a QR code carries.</summary>
/// <param name="Secret">The secret in Base32.</param>
/// <param name="Uri">The <c>otpauth://</c> URI with the secret, the account and the issuer.</param>
internal sealed record TotpEnrolmentResponse(string Secret, string Uri);

/// <summary>A code of the authenticator app being set up, which confirms it.</summary>
/// <param name="Code">The six digits the app shows.</param>
internal sealed record ConfirmTotpRequest(string Code);

/// <summary>
/// What setting up a second factor gave: the recovery codes, shown this once, when it was the user's first second
/// factor, and the passkey registered, if it was one.
/// </summary>
/// <param name="RecoveryCodes">The new recovery codes, or null when the user had a second factor already.</param>
/// <param name="Passkey">The passkey registered.</param>
internal sealed record MfaEnrolmentResponse(IReadOnlyList<string>? RecoveryCodes, PasskeyResponse? Passkey = null);

/// <summary>New recovery codes, shown this once; the earlier ones no longer work.</summary>
/// <param name="Codes">The codes.</param>
internal sealed record RecoveryCodesResponse(IReadOnlyList<string> Codes);

/// <summary>The options of a WebAuthn ceremony, for the browser's <c>navigator.credentials</c>.</summary>
/// <param name="Options">The <c>publicKey</c> options as JSON (WebAuthn level 3, <c>PublicKeyCredential*OptionsJSON</c>).</param>
internal sealed record PasskeyOptionsResponse(JsonElement Options);

/// <summary>A passkey the browser made, to register.</summary>
/// <param name="Credential">The credential as JSON, as <c>PublicKeyCredential.toJSON()</c> gives it.</param>
/// <param name="Name">A name for it, such as "Laptop".</param>
internal sealed record RegisterPasskeyRequest(JsonElement Credential, string? Name = null);

/// <summary>A second factor given to finish signing in.</summary>
/// <param name="Method"><c>totp</c> for an authenticator app's code, <c>recovery_code</c> for a recovery code.</param>
/// <param name="Code">The code.</param>
internal sealed record SecondFactorRequest(string Method, string Code);

/// <summary>A passkey's answer given to finish signing in.</summary>
/// <param name="Credential">The assertion as JSON, as <c>PublicKeyCredential.toJSON()</c> gives it.</param>
internal sealed record PasskeySecondFactorRequest(JsonElement Credential);

/// <summary>The second factors a sign-in waiting for one can be finished with.</summary>
/// <param name="Methods">Some of <c>totp</c>, <c>recovery_code</c> and <c>passkey</c>.</param>
internal sealed record SecondFactorMethodsResponse(IReadOnlyList<string> Methods);

/// <summary>The state of a WebAuthn ceremony between its options and the browser's answer, kept sealed in a cookie.</summary>
/// <param name="User">The user the ceremony is for.</param>
/// <param name="State">The passkey handler's state: the challenge and, for a registration, the user entity.</param>
internal sealed record PasskeyCeremony(UserId? User, string State);

/// <summary>The errors of the second factors.</summary>
internal static class MfaErrors
{
    public static Error CodeInvalid { get; } = new ValidationError([new("code", "The code is not right. Type the six digits the app shows now.")], IdentityErrorCodes.MfaCodeInvalid);

    public static Error NotStarted { get; } = Error.Conflict(IdentityErrorCodes.MfaNotStarted, "No authenticator app is being set up. Start again.");

    public static Error NotEnrolled { get; } = Error.Conflict(IdentityErrorCodes.MfaNotEnrolled, "Set up an authenticator app or a passkey first.");

    public static Error PasskeyInvalid { get; } = Error.Validation(IdentityErrorCodes.PasskeyInvalid, "The passkey could not be registered. Try again, or use another authenticator.");

    public static Error PasskeyNotFound { get; } = Error.NotFound(IdentityErrorCodes.PasskeyNotFound, "You have no passkey with this id.");

    public static Error SecondFactorInvalid { get; } = Error.Unauthenticated(IdentityErrorCodes.SecondFactorInvalid, "The second factor is not right, or the account cannot sign in now.");

    public static Error SecondFactorRequired { get; } = Error.Unauthenticated(IdentityErrorCodes.SecondFactorRequired, "The password is right. Finish signing in with your second factor.");

    public static Error SecondFactorExpired { get; } = Error.Unauthenticated(IdentityErrorCodes.SecondFactorExpired, "No sign-in is waiting for a second factor, or it waited too long. Sign in again.");
}

/// <summary>
/// The second factors of FR-ID-005: an authenticator app (TOTP, RFC 6238) whose secret the secret store keeps, single-use
/// recovery codes kept as hashes, and passkeys through ASP.NET Core Identity's passkey handler. Setting up the first
/// second factor issues the recovery codes and ends every other session of the user, so that each session left was
/// opened with the second factor; removing the last one removes the recovery codes. A wrong code given at sign-in
/// counts as a failed sign-in, towards the lockout.
/// </summary>
internal sealed class MfaService(
    IdentityDbContext context,
    UnitOfWork<IdentityDbContext> unit,
    ISecretStore secrets,
    IPasskeyHandler<User> passkeys,
    IdentityModuleOptions options,
    TimeProvider timeProvider)
{
    /// <summary>The issuer an authenticator app shows beside the account.</summary>
    public const string Issuer = "Prism AI Studio";

    /// <summary>The second factors the user has, by their wire names: what a sign-in can be finished with.</summary>
    public static async Task<IReadOnlyList<string>> MethodsAsync(IdentityDbContext context, User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(user);
        var methods = new List<string>();
        if (user.Mfa.TotpEnabled)
        {
            methods.Add(SecondFactorMethods.Totp);
        }

        if (await context.Passkeys.AnyAsync(passkey => passkey.UserId == user.Id, cancellationToken).ConfigureAwait(false))
        {
            methods.Add(SecondFactorMethods.Passkey);
        }

        if (methods.Count > 0 && user.Mfa.RecoveryCodes.Count > 0)
        {
            methods.Add(SecondFactorMethods.RecoveryCode);
        }

        return methods;
    }

    public async Task<Kernel.Result<MfaStatusResponse>> StatusAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var keys = await PasskeysOfAsync(id, cancellationToken).ConfigureAwait(false);
        return new MfaStatusResponse(user.Mfa.TotpEnabled || keys.Count > 0, user.Mfa.TotpEnabled, user.Mfa.RecoveryCodes.Count, keys);
    }

    /// <summary>Starts setting up an authenticator app: a new secret, kept by the secret store until a code confirms it.</summary>
    public async Task<Kernel.Result<TotpEnrolmentResponse>> BeginTotpAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var secret = OtpBase32.Encode(Totp.NewSecret());
        var reference = await secrets.StoreAsync(SecretScope.Platform, $"identity.totp.{id}", secret, cancellationToken).ConfigureAwait(false);
        var previous = user.BeginTotp(reference.Value, timeProvider.GetUtcNow());
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            await secrets.DeleteAsync(reference, cancellationToken).ConfigureAwait(false);
            return saved.Error;
        }

        await DeleteSecretsAsync([previous], cancellationToken).ConfigureAwait(false);
        return new TotpEnrolmentResponse(secret, Totp.Uri(IssuerName(), user.Email, secret));
    }

    /// <summary>
    /// Confirms the authenticator app being set up with a code of it. As the first second factor, it issues the recovery
    /// codes and ends every session of the user but the one given, which the caller marks as having the second factor.
    /// </summary>
    public async Task<Kernel.Result<MfaEnrolmentResponse>> ConfirmTotpAsync(UserId id, string? code, CancellationToken cancellationToken, string? keepSession = null)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.Mfa.PendingTotpSecret is not { } pending)
        {
            return MfaErrors.NotStarted;
        }

        var secret = OtpBase32.Decode(await secrets.RevealAsync(new SecretRef(pending), cancellationToken).ConfigureAwait(false));
        var now = timeProvider.GetUtcNow();
        if (secret is null || Totp.Match(secret, code, now, lastUsedStep: null) is not { } step)
        {
            return MfaErrors.CodeInvalid;
        }

        var first = !await HasSecondFactorAsync(user, cancellationToken).ConfigureAwait(false);
        var previous = user.EnableTotp(step, now);
        var codes = await EnrolledAsync(user, first, now, keepSession, cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await DeleteSecretsAsync([previous], cancellationToken).ConfigureAwait(false);
        return new MfaEnrolmentResponse(codes);
    }

    /// <summary>Removes the authenticator app; with no passkey left, the recovery codes go too, and the account's other sessions end
    /// (<see cref="LastRemovedAsync"/>). The value says whether a second factor is left.</summary>
    public async Task<Kernel.Result<bool>> DisableTotpAsync(UserId id, CancellationToken cancellationToken, string? keepSession = null)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var had = user.Mfa.TotpEnabled;
        var references = user.DisableTotp();
        var left = await context.Passkeys.AnyAsync(passkey => passkey.UserId == id, cancellationToken).ConfigureAwait(false);
        if (!left)
        {
            var now = timeProvider.GetUtcNow();
            user.IssueRecoveryCodes([], now);
            if (had)
            {
                await LastRemovedAsync(user, now, keepSession, cancellationToken).ConfigureAwait(false);
            }
        }

        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await DeleteSecretsAsync(references, cancellationToken).ConfigureAwait(false);
        return left;
    }

    /// <summary>New recovery codes, which replace the earlier ones; only for a user with a second factor.</summary>
    public async Task<Kernel.Result<RecoveryCodesResponse>> RegenerateRecoveryCodesAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (!await HasSecondFactorAsync(user, cancellationToken).ConfigureAwait(false))
        {
            return MfaErrors.NotEnrolled;
        }

        var codes = RecoveryCodes.New();
        user.IssueRecoveryCodes([.. codes.Select(RecoveryCodes.Hash)], timeProvider.GetUtcNow());
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : new RecoveryCodesResponse(codes);
    }

    /// <summary>The options of a passkey's registration for the browser, and the ceremony's state to keep until its answer.</summary>
    public async Task<Kernel.Result<(JsonElement Options, PasskeyCeremony Ceremony)>> BeginPasskeyRegistrationAsync(UserId id, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var created = await passkeys.MakeCreationOptionsAsync(new PasskeyUserEntity { Id = user.Id.ToString(), Name = user.Email, DisplayName = user.DisplayName }, http).ConfigureAwait(false);
        using var options = JsonDocument.Parse(created.CreationOptionsJson);
        return (options.RootElement.Clone(), new PasskeyCeremony(user.Id, created.AttestationState ?? string.Empty));
    }

    /// <summary>
    /// Registers the passkey the browser made in the ceremony: the framework checks the challenge, the origin, the
    /// relying party and the credential. As the first second factor, it issues the recovery codes and ends every session.
    /// </summary>
    public async Task<Kernel.Result<MfaEnrolmentResponse>> CompletePasskeyRegistrationAsync(UserId id, PasskeyCeremony? ceremony, string credentialJson, string? name, HttpContext http, CancellationToken cancellationToken, string? keepSession = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (ceremony is null || ceremony.User != id)
        {
            return MfaErrors.PasskeyInvalid;
        }

        var label = name?.Trim() is { Length: > 0 } given ? given[..Math.Min(given.Length, UserPasskey.MaximumNameLength)] : "Passkey";
        var attested = await passkeys.PerformAttestationAsync(new PasskeyAttestationContext { HttpContext = http, CredentialJson = credentialJson, AttestationState = ceremony.State }).ConfigureAwait(false);
        if (!attested.Succeeded || attested.UserEntity.Id != id.ToString())
        {
            return MfaErrors.PasskeyInvalid;
        }

        var now = timeProvider.GetUtcNow();
        var first = !await HasSecondFactorAsync(user, cancellationToken).ConfigureAwait(false);
        var passkey = Passkeys.From(new IdFactory(timeProvider).NewGuid(), id, attested.Passkey, label, now);
        context.Passkeys.Add(passkey);
        var codes = await EnrolledAsync(user, first, now, keepSession, cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : new MfaEnrolmentResponse(codes, Response(passkey));
    }

    /// <summary>Removes a passkey; with no second factor left, the recovery codes go too, and the account's other sessions end
    /// (<see cref="LastRemovedAsync"/>). The value says whether a second factor is left.</summary>
    public async Task<Kernel.Result<bool>> RemovePasskeyAsync(UserId id, Guid passkeyId, CancellationToken cancellationToken, string? keepSession = null)
    {
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        var passkey = await context.Passkeys.SingleOrDefaultAsync(candidate => candidate.Id == passkeyId && candidate.UserId == id, cancellationToken).ConfigureAwait(false);
        if (user is null || passkey is null)
        {
            return MfaErrors.PasskeyNotFound;
        }

        context.Passkeys.Remove(passkey);
        var left = user.Mfa.TotpEnabled || await context.Passkeys.AnyAsync(candidate => candidate.UserId == id && candidate.Id != passkeyId, cancellationToken).ConfigureAwait(false);
        if (!left)
        {
            var now = timeProvider.GetUtcNow();
            user.IssueRecoveryCodes([], now);
            await LastRemovedAsync(user, now, keepSession, cancellationToken).ConfigureAwait(false);
        }

        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : left;
    }

    /// <summary>
    /// Checks a code given as the second factor of a sign-in: the authenticator app's, within the window and not used
    /// before, or a recovery code, which is used up. A wrong code counts as a failed sign-in; the right one records the
    /// sign-in. Every failure is the same error.
    /// </summary>
    public async Task<Kernel.Result<User>> VerifyCodeAsync(UserId id, string? method, string? code, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (user is null || !user.CanSignIn(now))
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var accepted = method switch
        {
            SecondFactorMethods.Totp => await AcceptTotpAsync(user, code, now, cancellationToken).ConfigureAwait(false),
            SecondFactorMethods.RecoveryCode => !string.IsNullOrWhiteSpace(code) && user.UseRecoveryCode(RecoveryCodes.Hash(code)),
            _ => false,
        };
        return await ConcludeAsync(user, accepted, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The options of a passkey's assertion for the browser, for the user's own passkeys, and the ceremony's state.</summary>
    public async Task<Kernel.Result<(JsonElement Options, PasskeyCeremony Ceremony)>> BeginPasskeyAssertionAsync(UserId id, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var user = await LoadAsync(id, cancellationToken).ConfigureAwait(false);
        if (user is null || !await context.Passkeys.AnyAsync(passkey => passkey.UserId == id, cancellationToken).ConfigureAwait(false))
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var request = await passkeys.MakeRequestOptionsAsync(user, http).ConfigureAwait(false);
        using var options = JsonDocument.Parse(request.RequestOptionsJson);
        return (options.RootElement.Clone(), new PasskeyCeremony(user.Id, request.AssertionState ?? string.Empty));
    }

    /// <summary>
    /// The options of an assertion for any discoverable passkey of this relying party (T12.5; L08, section 1.1): no address is asked, no credential
    /// is listed, and the authenticator offers the person the passkeys it holds for the site. The ceremony names no user until the assertion does.
    /// </summary>
    public async Task<(JsonElement Options, PasskeyCeremony Ceremony)> BeginDiscoverablePasskeyAssertionAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var request = await passkeys.MakeRequestOptionsAsync(null, http).ConfigureAwait(false);
        using var options = JsonDocument.Parse(request.RequestOptionsJson);
        return (options.RootElement.Clone(), new PasskeyCeremony(null, request.AssertionState ?? string.Empty));
    }

    /// <summary>
    /// Checks the assertion of a discoverable passkey: the framework finds the passkey by its credential and the user by the handle the
    /// authenticator returned, and checks the challenge, the origin, the signature and the counter. The user must be able to sign in; the counter
    /// is recorded. A passkey nobody holds, or a failed check, signs nobody in and counts against nobody.
    /// </summary>
    public async Task<Kernel.Result<User>> VerifyDiscoverablePasskeyAsync(PasskeyCeremony ceremony, string credentialJson, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ceremony);
        ArgumentNullException.ThrowIfNull(http);
        if (ceremony.User is not null)
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var asserted = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = http, CredentialJson = credentialJson, AssertionState = ceremony.State }).ConfigureAwait(false);
        if (!asserted.Succeeded)
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var id = asserted.User.Id;
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (user is null || !user.CanSignIn(now))
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var credential = asserted.Passkey.CredentialId;
        var stored = await context.Passkeys.SingleAsync(passkey => passkey.UserId == id && passkey.CredentialId == credential, cancellationToken).ConfigureAwait(false);
        stored.RecordUse(asserted.Passkey.SignCount, asserted.Passkey.IsBackedUp, now);
        return await ConcludeAsync(user, accepted: true, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Checks a passkey's assertion given as the second factor of a sign-in: the framework checks the challenge, the
    /// origin, the signature and the counter against the user's own passkey. The counter is recorded; a failure counts
    /// as a failed sign-in.
    /// </summary>
    public async Task<Kernel.Result<User>> VerifyPasskeyAsync(UserId id, PasskeyCeremony? ceremony, string credentialJson, HttpContext http, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (user is null || !user.CanSignIn(now))
        {
            return MfaErrors.SecondFactorInvalid;
        }

        var accepted = false;
        if (ceremony is not null && ceremony.User == id)
        {
            var asserted = await passkeys.PerformAssertionAsync(new PasskeyAssertionContext { HttpContext = http, CredentialJson = credentialJson, AssertionState = ceremony.State }).ConfigureAwait(false);
            if (asserted.Succeeded && asserted.User.Id == id)
            {
                var credential = asserted.Passkey.CredentialId;
                var stored = await context.Passkeys.SingleAsync(passkey => passkey.UserId == id && passkey.CredentialId == credential, cancellationToken).ConfigureAwait(false);
                stored.RecordUse(asserted.Passkey.SignCount, asserted.Passkey.IsBackedUp, now);
                accepted = true;
            }
        }

        return await ConcludeAsync(user, accepted, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes every second factor of a user (FR-ADM-001, for a user who lost them all): the authenticator app, the
    /// passkeys and the recovery codes; the user's sessions end.
    /// </summary>
    public async Task<Kernel.Result<bool>> ResetAsync(UserId id, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.Status != UserStatus.Deleted, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var references = user.ClearMfa();
        context.Passkeys.RemoveRange(await context.Passkeys.Where(passkey => passkey.UserId == id).ToListAsync(cancellationToken).ConfigureAwait(false));
        await UserAdministration.EndSessionsAsync(context, id, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        await DeleteSecretsAsync(references, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Whether the user has a second factor: an authenticator app or a passkey.</summary>
    public async Task<bool> HasSecondFactorAsync(User user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.Mfa.TotpEnabled || await context.Passkeys.AnyAsync(passkey => passkey.UserId == user.Id, cancellationToken).ConfigureAwait(false);
    }

    public static PasskeyResponse Response(UserPasskey passkey) => new(passkey.Id, passkey.Name, passkey.CreatedAt, passkey.LastUsedAt);

    private async Task<bool> AcceptTotpAsync(User user, string? code, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (user.Mfa.TotpSecret is not { } reference)
        {
            return false;
        }

        var secret = OtpBase32.Decode(await secrets.RevealAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false));
        if (secret is null || Totp.Match(secret, code, now, user.Mfa.TotpLastStep) is not { } step)
        {
            return false;
        }

        user.UseTotpStep(step);
        return true;
    }

    // A wrong second factor counts as a failed sign-in, which must stay although the answer is a failure; the right one
    // records the sign-in.
    private async Task<Kernel.Result<User>> ConcludeAsync(User user, bool accepted, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (accepted)
        {
            user.RecordSignIn(now);
        }
        else
        {
            user.RecordFailedSecondFactor(now, options.MaximumFailedSignIns, options.LockoutDuration);
        }

        var saved = await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return accepted ? user : MfaErrors.SecondFactorInvalid;
    }

    // The first second factor issues the recovery codes and ends every other session, so that each one left had the
    // second factor: the one it was set up in, which the caller marks as having it.
    private async Task<IReadOnlyList<string>?> EnrolledAsync(User user, bool first, DateTimeOffset now, string? keepSession, CancellationToken cancellationToken)
    {
        if (!first)
        {
            return null;
        }

        var codes = RecoveryCodes.New();
        user.IssueRecoveryCodes([.. codes.Select(RecoveryCodes.Hash)], now);
        await foreach (var session in context.Sessions.Where(session => session.UserId == user.Id && session.RevokedAt == null && session.Id != keepSession).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            session.Revoke(now);
        }

        return codes;
    }

    // The last second factor gone: every other session of the account ends, as each was opened with a second factor the account no longer
    // has, and a workspace whose policy asks for one would go on admitting it. The session it was removed in stays, and the caller marks it
    // as having none.
    private async Task LastRemovedAsync(User user, DateTimeOffset now, string? keepSession, CancellationToken cancellationToken)
    {
        await foreach (var session in context.Sessions.Where(session => session.UserId == user.Id && session.RevokedAt == null && session.Id != keepSession).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            session.Revoke(now);
        }
    }

    private async Task<IReadOnlyList<PasskeyResponse>> PasskeysOfAsync(UserId id, CancellationToken cancellationToken) =>
        [.. (await context.Passkeys.AsNoTracking().Where(passkey => passkey.UserId == id).OrderBy(passkey => passkey.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Response)];

    private Task<User?> LoadAsync(UserId id, CancellationToken cancellationToken) =>
        context.Users.SingleOrDefaultAsync(user => user.Id == id && user.Status == UserStatus.Active, cancellationToken);

    private async Task DeleteSecretsAsync(IEnumerable<string?> references, CancellationToken cancellationToken)
    {
        foreach (var reference in references.OfType<string>())
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }
    }

    // The issuer an app shows, with the platform's host when it has a public address, so that two installations differ.
    private string IssuerName() =>
        Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var address) ? $"{Issuer} ({address.Host})" : Issuer;
}

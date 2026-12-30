using System.Diagnostics.CodeAnalysis;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Contracts;

/// <summary>A request to sign in with an email address and a password.</summary>
/// <param name="Email">The email address.</param>
/// <param name="Password">The password.</param>
public sealed record SignInRequest(string Email, string Password);

/// <summary>A request to register an account.</summary>
/// <param name="Email">The email address.</param>
/// <param name="Password">The password.</param>
/// <param name="DisplayName">The name shown to others.</param>
/// <param name="InvitationToken">The token of an invitation of the address, which registration by invitation only needs.</param>
public sealed record RegisterRequest(string Email, string Password, string DisplayName, string? InvitationToken = null);

/// <summary>A request to create the first platform administrator of a new installation.</summary>
/// <param name="Code">The one-time bootstrap code the host printed to its log.</param>
/// <param name="Email">The administrator's email address.</param>
/// <param name="Password">The administrator's password.</param>
/// <param name="DisplayName">The administrator's name.</param>
public sealed record BootstrapRequest(string Code, string Email, string Password, string DisplayName);

/// <summary>A request for a password-reset email.</summary>
/// <param name="Email">The email address of the account.</param>
[ExcludeFromCodeCoverage(Justification = "A data contract of the code that waits in Received (account deletion, password reset); nothing compiled uses it yet.")]
public sealed record PasswordResetRequestRequest(string Email);

/// <summary>A request to set a new password with the token of a reset email.</summary>
/// <param name="Token">The token from the email.</param>
/// <param name="NewPassword">The new password.</param>
public sealed record PasswordResetRequest(string Token, string NewPassword);

/// <summary>A request to confirm an email address with the token of a confirmation email.</summary>
/// <param name="Token">The token from the email.</param>
public sealed record ConfirmEmailRequest(string Token);

/// <summary>A request to change the signed-in user's password.</summary>
/// <param name="CurrentPassword">The password now.</param>
/// <param name="NewPassword">The new password.</param>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <summary>A change to the signed-in user's profile. A null member is left as it is.</summary>
/// <param name="DisplayName">The name shown to others.</param>
/// <param name="Locale">The language and region, such as <c>en-GB</c>.</param>
/// <param name="TimeZone">The IANA time zone, such as <c>Europe/London</c>.</param>
/// <param name="Theme">The theme: <c>system</c>, <c>light</c> or <c>dark</c>.</param>
public sealed record UpdateProfileRequest(string? DisplayName = null, string? Locale = null, string? TimeZone = null, string? Theme = null);

/// <summary>The signed-in user's profile.</summary>
/// <param name="Id">The user's id.</param>
/// <param name="Email">The email address.</param>
/// <param name="DisplayName">The name shown to others.</param>
/// <param name="EmailConfirmed">Whether the address has been confirmed.</param>
/// <param name="IsPlatformAdmin">Whether the user administers the platform.</param>
/// <param name="Locale">The language and region.</param>
/// <param name="TimeZone">The IANA time zone.</param>
/// <param name="Theme">The theme.</param>
public sealed record ProfileResponse(UserId Id, string Email, string DisplayName, bool EmailConfirmed, bool IsPlatformAdmin, string Locale, string TimeZone, string Theme);

/// <summary>A request to send the confirmation email of an address again.</summary>
/// <param name="Email">The address of the account.</param>
public sealed record ResendConfirmationRequest(string Email);

/// <summary>
/// A request to delete the signed-in user's account (FR-ID-042). The address is typed again as a confirmation, and the
/// password with it for an account that has one.
/// </summary>
/// <param name="Email">The account's email address, as a confirmation.</param>
/// <param name="Password">The password, for an account that signs in with one.</param>
[ExcludeFromCodeCoverage(Justification = "A data contract of the code that waits in Received (account deletion, password reset); nothing compiled uses it yet.")]
public sealed record DeleteAccountRequest(string Email, string? Password = null);

/// <summary>An external identity provider the sign-in page offers (FR-ID-003).</summary>
/// <param name="Id">The provider's id, which names it in <c>/api/v1/auth/external/{provider}/start</c>.</param>
/// <param name="DisplayName">The name to show on its button.</param>
/// <param name="Kind">What it is: <c>microsoft</c>, <c>google</c>, <c>github</c> or <c>oidc</c>.</param>
public sealed record ExternalProviderResponse(string Id, string DisplayName, string Kind);

/// <summary>The anti-forgery token a state-changing request carries, and the header it goes in.</summary>
/// <param name="Token">The token.</param>
/// <param name="HeaderName">The request header that carries it.</param>
[ExcludeFromCodeCoverage(Justification = "A data contract of the code that waits in Received (account deletion, password reset); nothing compiled uses it yet.")]
public sealed record AntiforgeryResponse(string Token, string HeaderName);

/// <summary>
/// A user was registered (integration event <c>identity.user_registered</c>). The Workspaces part of the identity
/// module gives the user a personal workspace when it receives it (FR-ID-010).
/// </summary>
/// <param name="UserId">The new user.</param>
/// <param name="Email">The normalised email address.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="IsPlatformAdmin">Whether the user is the platform administrator of a bootstrap.</param>
[ExcludeFromCodeCoverage(Justification = "A data contract of the code that waits in Received (account deletion, password reset); nothing compiled uses it yet.")]
public sealed record UserRegistered(UserId UserId, string Email, string DisplayName, bool IsPlatformAdmin)
{
    /// <inheritdoc />
    public static string EventType => "identity.user_registered";
}

/// <summary>
/// A user's account was deleted (integration event <c>identity.user_deleted</c>, FR-ID-042), with the payload
/// <c>{ "userId": "&lt;id&gt;" }</c>: a SCIM deletion writes it in the transaction that marks the account deleted, and the Workspaces module
/// erases the person in each of their workspaces when it receives it, as an administrator's privacy request of kind <c>delete</c> would (T11.6).
/// </summary>
/// <param name="UserId">The user, whose id stays as the author of what remains in shared workspaces.</param>
public sealed record UserDeleted(UserId UserId)
{
    /// <inheritdoc />
    public static string EventType => "identity.user_deleted";
}

/// <summary>The accounts that were deleted, for the module that erases a deleted person in their workspaces (T11.6): when that erasure is done, the
/// account's row gives up what it still holds of the person.</summary>
public interface IDeletedAccounts
{
    /// <summary>Removes the personal data of a deleted account from its row, as the erasure of the person completes: the address, so that it can
    /// register again, the name, the password, the second factors, the sign-ins with an identity provider, the provisioning link, the group
    /// memberships and the sessions. The identifier stays, as the audit trail and what remains in shared workspaces name it. False when the
    /// account is not deleted, or was erased before.</summary>
    ValueTask<bool> EraseAsync(Guid user, CancellationToken cancellationToken);
}

/// <summary>The stable codes of the identity module's errors.</summary>
public static class IdentityErrorCodes
{
    /// <summary>Sign-in failed. The same code whatever the reason, so that it reveals nothing about the account.</summary>
    public const string InvalidCredentials = "studio.auth.sign_in_failed";

    /// <summary>Self-registration is not open.</summary>
    public const string RegistrationClosed = "studio.auth.registration_closed";

    /// <summary>The installation already has a user, so bootstrap is over.</summary>
    public const string BootstrapUnavailable = "studio.auth.bootstrap_unavailable";

    /// <summary>The bootstrap code is wrong.</summary>
    public const string BootstrapCodeInvalid = "studio.auth.bootstrap_code_invalid";

    /// <summary>The token of an email link is unknown, used or expired.</summary>
    public const string TokenInvalid = "studio.auth.token_invalid";

    /// <summary>The request needs a signed-in user.</summary>
    public const string Required = "studio.auth.required";

    /// <summary>A credential was sent over plain HTTP outside development.</summary>
    public const string HttpsRequired = "studio.auth.https_required";

    /// <summary>A state-changing request did not carry a valid anti-forgery token.</summary>
    public const string AntiforgeryFailed = "studio.auth.forgery_failed";

    /// <summary>The current password given is wrong.</summary>
    public const string PasswordMismatch = "studio.user.password_mismatch";

    /// <summary>The user no longer exists.</summary>
    public const string UserNotFound = "studio.user.not_found";

    /// <summary>The password is right, but the address is not confirmed yet and the installation sends email: confirm it first.</summary>
    public const string EmailUnconfirmed = "studio.auth.email_unconfirmed";

    /// <summary>The external provider is not configured or not enabled.</summary>
    public const string ExternalProviderUnknown = "studio.auth.external_provider_unknown";

    /// <summary>The answer of the external provider does not belong to a sign-in this browser started, or has expired.</summary>
    public const string ExternalStateInvalid = "studio.auth.external_state_invalid";

    /// <summary>The external provider gave no address it has verified, so no account can be created or linked.</summary>
    public const string ExternalEmailUnverified = "studio.auth.external_email_unverified";

    /// <summary>The external provider refused the sign-in, or its answer could not be checked.</summary>
    public const string ExternalFailed = "studio.auth.external_failed";

    /// <summary>The account owns workspaces besides the personal one: transfer or delete them first.</summary>
    public const string OwnsWorkspaces = "studio.account.owns_workspaces";

    /// <summary>The address or the password typed as the confirmation of a deletion is wrong.</summary>
    public const string DeletionUnconfirmed = "studio.account.deletion_unconfirmed";

    /// <summary>An administrator created an account with an address another account has.</summary>
    public const string EmailTaken = "studio.user.email_taken";

    /// <summary>The change would leave the platform without an active platform administrator (FR-ADM-001).</summary>
    public const string LastPlatformAdmin = "studio.user.last_platform_admin";

    /// <summary>An operator asked to disable or delete their own account, to remove its second factors, or to stop being an operator: another
    /// operator does that.</summary>
    public const string OwnAccount = "studio.user.own_account";

    /// <summary>The password is right and the account has a second factor: give it at <c>/api/v1/auth/second-factor</c> (FR-ID-005).</summary>
    public const string SecondFactorRequired = "studio.auth.mfa_required";

    /// <summary>No sign-in is waiting for a second factor in this browser, or it waited too long: sign in again.</summary>
    public const string SecondFactorExpired = "studio.auth.second_factor_expired";

    /// <summary>The code or the passkey given as a second factor is wrong, used already or of another account.</summary>
    public const string SecondFactorInvalid = "studio.auth.sign_in_failed";

    /// <summary>The code of the authenticator app being set up is wrong.</summary>
    public const string MfaCodeInvalid = "studio.mfa.code_invalid";

    /// <summary>No authenticator app is being set up: start again.</summary>
    public const string MfaNotStarted = "studio.mfa.not_started";

    /// <summary>The action needs a second factor the user does not have.</summary>
    public const string MfaNotEnrolled = "studio.mfa.not_enrolled";

    /// <summary>The passkey could not be registered: the browser's answer did not check out.</summary>
    public const string PasskeyInvalid = "studio.mfa.passkey_invalid";

    /// <summary>The user has no passkey with this id.</summary>
    public const string PasskeyNotFound = "studio.mfa.passkey_not_found";

    /// <summary>There is no group with this id (FR-ID-007).</summary>
    public const string GroupNotFound = "studio.group.not_found";

    /// <summary>There is no provisioning token with this id.</summary>
    public const string ScimTokenNotFound = "studio.scim_token.not_found";

    /// <summary>The provisioning token is unknown, revoked or expired.</summary>
    public const string ScimTokenInvalid = "studio.scim_token.invalid";
}

using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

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

/// <summary>The anti-forgery token a state-changing request carries, and the header it goes in.</summary>
/// <param name="Token">The token.</param>
/// <param name="HeaderName">The request header that carries it.</param>
public sealed record AntiforgeryResponse(string Token, string HeaderName);

/// <summary>
/// A user was registered (integration event <c>identity.user_registered</c>). The Workspaces part of the identity
/// module gives the user a personal workspace when it receives it (FR-ID-010).
/// </summary>
/// <param name="UserId">The new user.</param>
/// <param name="Email">The normalised email address.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="IsPlatformAdmin">Whether the user is the platform administrator of a bootstrap.</param>
public sealed record UserRegistered(UserId UserId, string Email, string DisplayName, bool IsPlatformAdmin) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.user_registered";
}

/// <summary>The stable codes of the identity module's errors.</summary>
public static class IdentityErrorCodes
{
    /// <summary>Sign-in failed. The same code whatever the reason, so that it reveals nothing about the account.</summary>
    public const string InvalidCredentials = "auth.invalid_credentials";

    /// <summary>Self-registration is not open.</summary>
    public const string RegistrationClosed = "auth.registration_closed";

    /// <summary>The installation already has a user, so bootstrap is over.</summary>
    public const string BootstrapUnavailable = "auth.bootstrap_unavailable";

    /// <summary>The bootstrap code is wrong.</summary>
    public const string BootstrapCodeInvalid = "auth.bootstrap_code_invalid";

    /// <summary>The token of an email link is unknown, used or expired.</summary>
    public const string TokenInvalid = "auth.token_invalid";

    /// <summary>The request needs a signed-in user.</summary>
    public const string Required = "auth.required";

    /// <summary>A credential was sent over plain HTTP outside development.</summary>
    public const string HttpsRequired = "auth.https_required";

    /// <summary>A state-changing request did not carry a valid anti-forgery token.</summary>
    public const string AntiforgeryFailed = "auth.antiforgery_failed";

    /// <summary>The current password given is wrong.</summary>
    public const string PasswordMismatch = "user.password_mismatch";

    /// <summary>The user no longer exists.</summary>
    public const string UserNotFound = "user.not_found";
}

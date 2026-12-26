using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Localization;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Security;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>Who may register an account themselves.</summary>
internal enum RegistrationMode
{
    /// <summary>Nobody: accounts come from bootstrap and administrators.</summary>
    Closed,

    /// <summary>Anyone with an email address.</summary>
    Open,

    /// <summary>Only people invited to a workspace, with the token of a pending invitation of their address.</summary>
    InvitationOnly,
}

/// <summary>
/// Who may register now (FR-ADM-001, 003): the runtime setting <c>identity.registration</c> when an administrator set
/// it (<see cref="RegistrationSetting"/>), otherwise <c>Prism:Rag:Identity:Registration</c> as the host was started with.
/// A change applies on every host within seconds.
/// </summary>
internal sealed class RegistrationPolicy(IdentityModuleOptions options, IServiceProvider services)
{
    public async Task<RegistrationMode> ModeAsync(CancellationToken cancellationToken) =>
        await RegistrationSetting.ReadAsync(services, cancellationToken).ConfigureAwait(false) switch
        {
            "closed" => RegistrationMode.Closed,
            "open" => RegistrationMode.Open,
            "invitation-only" => RegistrationMode.InvitationOnly,
            _ => options.Registration,
        };
}

/// <summary>How the module sends email; with no host, emails are not sent.</summary>
internal sealed class SmtpOptions
{
    /// <summary>The SMTP server; without it, no email is sent and email addresses need no confirmation.</summary>
    public string? Host { get; set; }

    /// <summary>The port of the SMTP server.</summary>
    public int Port { get; set; } = 587;

    /// <summary>Whether the connection to the SMTP server is encrypted with TLS.</summary>
    public bool EnableSsl { get; set; } = true;

    /// <summary>The sender address of the emails, such as <c>Prism-RAG &lt;no-reply@example.com&gt;</c>.</summary>
    public string? From { get; set; }

    /// <summary>The login of the SMTP server, when it asks for one.</summary>
    public string? UserName { get; set; }

    /// <summary>The password of the SMTP login; give it through the secret store or the environment, never in a file.</summary>
    public string? Password { get; set; }
}

/// <summary>The settings of the identity module, read from <c>Prism:Rag:Identity</c>.</summary>
internal sealed class IdentityModuleOptions
{
    /// <summary>The configuration section these options are read from.</summary>
    public const string Section = "Prism:Rag:Identity";

    /// <summary>Who may register at start-up; the runtime setting <c>identity.registration</c> overrides it.</summary>
    public RegistrationMode Registration { get; set; } = RegistrationMode.Closed;

    /// <summary>How many failed sign-ins in a row lock an account.</summary>
    public int MaximumFailedSignIns { get; set; } = 5;

    /// <summary>How long a locked account stays locked.</summary>
    public TimeSpan LockoutDuration { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a session lasts without a request; each request extends it.</summary>
    public TimeSpan SessionSlidingExpiration { get; set; } = TimeSpan.FromHours(8);

    /// <summary>The longest a session lasts, however active it is.</summary>
    public TimeSpan SessionAbsoluteExpiration { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How long a password reset link stays valid.</summary>
    public TimeSpan PasswordResetLifetime { get; set; } = TimeSpan.FromMinutes(60);

    /// <summary>How long an email confirmation link stays valid.</summary>
    public TimeSpan EmailConfirmationLifetime { get; set; } = TimeSpan.FromHours(24);

    /// <summary>How long an invitation to a workspace stays valid.</summary>
    public TimeSpan InvitationLifetime { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The fewest characters a password may have.</summary>
    public int MinimumPasswordLength { get; set; } = 12;

    /// <summary>The address of the web client, for the links in emails, such as <c>https://rag.example.com</c>.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>A fixed bootstrap code instead of a generated one, for automated installs. Generated when empty.</summary>
    public string? BootstrapCode { get; set; }

    /// <summary>How the module sends email.</summary>
    public SmtpOptions Smtp { get; } = new();

    /// <summary>The external identity providers (FR-ID-003), by id: <c>Prism:Rag:Identity:ExternalProviders:{id}</c>.</summary>
    public Dictionary<string, ExternalProviderOptions> ExternalProviders { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The hosts' own Data Protection key ring (session cookies, anti-forgery, embed tokens, external sign-in, second
    /// factors), kept in the database and encrypted with a key-encryption key from outside it. Production refuses
    /// <c>KeyEncryption</c> <c>None</c>; the deployment setting <c>Prism:Rag:Security:KeyEncryptionKeyFile</c> sets <c>Key</c>.
    /// </summary>
    public KeyRingSettings DataProtection { get; } = new();
}

/// <summary>The outcome of checking a password against a hash.</summary>
internal enum PasswordCheck
{
    Failed,
    Success,

    /// <summary>The password is right, but the hash is of an older strength and is replaced.</summary>
    SuccessRehashNeeded,
}

/// <summary>Hashes passwords. Implemented with Argon2id (<see cref="Infrastructure.Argon2PasswordHasher"/>).</summary>
internal interface IPasswordHasher
{
    string Hash(string password);

    PasswordCheck Verify(string hash, string password);
}

/// <summary>An email to send.</summary>
internal sealed record EmailMessage(string To, string Subject, string Body);

/// <summary>Sends email. Without SMTP settings nothing is sent.</summary>
internal interface IEmailSender
{
    bool IsConfigured { get; }

    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>The one-time code that guards bootstrap while no user exists.</summary>
internal interface IBootstrapCode
{
    /// <summary>Uses the code up if it is the one; true when it was.</summary>
    bool TryConsume(string code);
}

/// <summary>The password rules: a length, and not the email address.</summary>
internal static class PasswordPolicy
{
    public const int MaximumLength = 128;

    public static IEnumerable<KeyValuePair<string, string>> Check(string? password, int minimum, string field, string? email = null)
    {
        if (password is null || password.Length < minimum)
        {
            yield return new(field, $"Use at least {minimum} characters.");
        }
        else if (password.Length > MaximumLength)
        {
            yield return new(field, $"Use at most {MaximumLength} characters.");
        }
        else if (email is not null && string.Equals(password.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            yield return new(field, "The password cannot be the email address.");
        }
    }
}

/// <summary>Emailed tokens: random, and kept only as a hash.</summary>
internal static class Tokens
{
    public static string New() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>The errors of the module's handlers.</summary>
internal static class IdentityErrors
{
    public static Error InvalidCredentials { get; } = Error.Unauthenticated(IdentityErrorCodes.InvalidCredentials, "The email or the password is wrong, or the account cannot sign in now.");

    public static Error RegistrationClosed { get; } = Error.Forbidden(IdentityErrorCodes.RegistrationClosed, "Registration is not open. Ask an administrator for an account or an invitation.");

    public static Error BootstrapUnavailable { get; } = Error.Conflict(IdentityErrorCodes.BootstrapUnavailable, "This installation already has users; bootstrap is over.");

    public static Error BootstrapCodeInvalid { get; } = Error.Unauthenticated(IdentityErrorCodes.BootstrapCodeInvalid, "The bootstrap code is wrong. Use the code the host printed to its log.");

    public static Error TokenInvalid { get; } = Error.Validation(IdentityErrorCodes.TokenInvalid, "The link is not valid any more. Ask for a new one.");

    public static Error PasswordMismatch { get; } = new ValidationError([new("currentPassword", "The current password is wrong.")], IdentityErrorCodes.PasswordMismatch);

    public static Error UserNotFound { get; } = Error.NotFound(IdentityErrorCodes.UserNotFound, "The user does not exist.");

    public static Error EmailUnconfirmed { get; } = Error.Forbidden(IdentityErrorCodes.EmailUnconfirmed, "Confirm your email address first: use the link of the confirmation email, or ask for a new one.");
}

/// <summary>
/// The user whose first factor was right. With <paramref name="SecondFactors"/>, the sign-in waits for one of them
/// (FR-ID-005); without, it succeeded.
/// </summary>
internal sealed record SignedInUser(UserId Id, string Email, string DisplayName, bool IsPlatformAdmin, IReadOnlyList<string> SecondFactors)
{
    public SignedInUser(UserId id, string email, string displayName, bool isPlatformAdmin)
        : this(id, email, displayName, isPlatformAdmin, [])
    {
    }
}

/// <summary>What a registration did. The user is null when the address was taken: the caller learns nothing of it.</summary>
internal sealed record RegistrationOutcome(UserId? Created);

internal sealed record RegisterUserCommand(string Email, string Password, string DisplayName, string? InvitationToken = null) : ICommand<RegistrationOutcome>;

internal sealed record SignInCommand(string Email, string Password) : ICommand<SignedInUser>;

internal sealed record ChangePasswordCommand(UserId User, string CurrentPassword, string NewPassword) : ICommand<bool>;

internal sealed record RequestPasswordResetCommand(string Email) : ICommand<bool>;

internal sealed record ResetPasswordCommand(string Token, string NewPassword) : ICommand<bool>;

internal sealed record ConfirmEmailCommand(string Token) : ICommand<bool>;

internal sealed record ResendConfirmationCommand(string Email) : ICommand<bool>;

internal sealed record BootstrapCommand(string Code, string Email, string Password, string DisplayName) : ICommand<UserId>;

internal sealed record GetProfileQuery(UserId User) : IQuery<ProfileResponse>;

internal sealed record UpdateProfileCommand(UserId User, UpdateProfileRequest Change) : ICommand<ProfileResponse>;

/// <summary>Checks the passwords of the commands that set one.</summary>
internal sealed class PasswordValidators(IdentityModuleOptions options) :
    IRequestValidator<RegisterUserCommand>,
    IRequestValidator<BootstrapCommand>,
    IRequestValidator<ResetPasswordCommand>,
    IRequestValidator<ChangePasswordCommand>
{
    public IEnumerable<KeyValuePair<string, string>> Validate(RegisterUserCommand request) =>
        PasswordPolicy.Check(request.Password, options.MinimumPasswordLength, "password", request.Email);

    public IEnumerable<KeyValuePair<string, string>> Validate(BootstrapCommand request) =>
        PasswordPolicy.Check(request.Password, options.MinimumPasswordLength, "password", request.Email);

    public IEnumerable<KeyValuePair<string, string>> Validate(ResetPasswordCommand request) =>
        PasswordPolicy.Check(request.NewPassword, options.MinimumPasswordLength, "newPassword");

    public IEnumerable<KeyValuePair<string, string>> Validate(ChangePasswordCommand request) =>
        PasswordPolicy.Check(request.NewPassword, options.MinimumPasswordLength, "newPassword");
}

/// <summary>
/// Registers a user when registration is open. A taken address is answered exactly as a new one, so that the
/// endpoint cannot be used to find out who has an account; the owner of the address is emailed instead.
/// </summary>
internal sealed class RegisterUserHandler(IdentityDbContext users, IPasswordHasher hasher, IEmailSender email, IdentityModuleOptions options, RegistrationPolicy registration, TimeProvider timeProvider) :
    ICommandHandler<RegisterUserCommand, RegistrationOutcome>
{
    public async Task<Result<RegistrationOutcome>> HandleAsync(RegisterUserCommand command, CancellationToken cancellationToken)
    {
        var mode = await registration.ModeAsync(cancellationToken).ConfigureAwait(false);
        if (mode == RegistrationMode.Closed)
        {
            return IdentityErrors.RegistrationClosed;
        }

        var normalised = EmailAddress.Normalise(command.Email);
        if (normalised.IsFailure)
        {
            return normalised.Error;
        }

        if (mode == RegistrationMode.InvitationOnly && !await IsInvitedAsync(normalised.Value, command.InvitationToken, cancellationToken).ConfigureAwait(false))
        {
            return IdentityErrors.RegistrationClosed;
        }

        var existing = await users.Users.Where(user => user.Email == normalised.Value).Select(user => user.Preferences.Locale).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (email.IsConfigured)
            {
                // Someone else may have typed the address, so the warning is in the language of the account it belongs to.
                await email.SendAsync(EmailTemplates.Render(EmailTemplates.RegisterExists, normalised.Value, PlatformLanguages.Of(existing)), cancellationToken).ConfigureAwait(false);
            }

            return new RegistrationOutcome(null);
        }

        var now = timeProvider.GetUtcNow();
        var user = User.Create(UserId.New(new IdFactory(timeProvider)), normalised.Value, command.DisplayName, hasher.Hash(command.Password), isPlatformAdmin: false, now);
        if (user.IsFailure)
        {
            return user.Error;
        }

        users.Users.Add(user.Value);
        await EmailConfirmation.SendAsync(users, email, options, user.Value, now, cancellationToken).ConfigureAwait(false);
        return new RegistrationOutcome(user.Value.Id);
    }

    // The token of a pending, unexpired invitation sent to this very address; the invitation stays to be accepted.
    private async Task<bool> IsInvitedAsync(string address, string? token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var hash = Tokens.Hash(token);
        var now = timeProvider.GetUtcNow();
        return await users.Invitations.AnyAsync(
            invitation => invitation.TokenHash == hash && invitation.Email == address && invitation.Status == InvitationStatus.Pending && invitation.ExpiresAt > now,
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Sends the confirmation email of a new address, when email is configured.</summary>
internal static class EmailConfirmation
{
    public static async Task SendAsync(IdentityDbContext users, IEmailSender email, IdentityModuleOptions options, User user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!email.IsConfigured)
        {
            return;
        }

        var token = Tokens.New();
        users.Tokens.Add(new UserToken(Guid.CreateVersion7(now), user.Id, TokenPurpose.EmailConfirmation, Tokens.Hash(token), now + options.EmailConfirmationLifetime));
        var message = EmailTemplates.Render(EmailTemplates.Confirm, user.Email, CultureInfo.CurrentUICulture, new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = Links.Of(options, "confirm-email", token) });
        await email.SendAsync(message, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The links of emails, to the web client's pages.</summary>
internal static class Links
{
    public static string Of(IdentityModuleOptions options, string page, string token) =>
        $"{(options.PublicBaseUrl ?? string.Empty).TrimEnd('/')}/{page}?token={Uri.EscapeDataString(token)}";
}

/// <summary>
/// Checks credentials. Every failure is the same error, and an unknown address costs the same work as a known
/// one (a hash is verified either way), so that neither the answer nor its timing tells whether the account
/// exists. Failures are counted and lock the account for a while; a hash of an older strength is replaced. When the
/// installation sends email, an address must be confirmed before its account signs in (FR-ID-004); only the right
/// password learns that.
/// </summary>
internal sealed class SignInHandler(IdentityDbContext users, UnitOfWork<IdentityDbContext> unit, IPasswordHasher hasher, IEmailSender email, IdentityModuleOptions options, TimeProvider timeProvider) :
    ICommandHandler<SignInCommand, SignedInUser>
{
    private static readonly Lazy<string> _decoy = new(() => new Infrastructure.Argon2PasswordHasher().Hash("not a password anyone has"));

    public async Task<Result<SignedInUser>> HandleAsync(SignInCommand command, CancellationToken cancellationToken)
    {
        var normalised = EmailAddress.Normalise(command.Email);
        var user = normalised.IsSuccess
            ? await users.Users.SingleOrDefaultAsync(candidate => candidate.Email == normalised.Value, cancellationToken).ConfigureAwait(false)
            : null;
        if (user?.PasswordHash is not { } hash)
        {
            hasher.Verify(_decoy.Value, command.Password ?? string.Empty);
            return IdentityErrors.InvalidCredentials;
        }

        var now = timeProvider.GetUtcNow();
        var check = hasher.Verify(hash, command.Password ?? string.Empty);
        if (!user.CanSignIn(now) || check == PasswordCheck.Failed)
        {
            if (user.CanSignIn(now))
            {
                user.RecordFailedSignIn(now, options.MaximumFailedSignIns, options.LockoutDuration);

                // A failure is returned, which discards a command's changes; the count must stay, so it is saved here.
                await unit.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            return IdentityErrors.InvalidCredentials;
        }

        if (email.IsConfigured && !user.EmailConfirmed)
        {
            return IdentityErrors.EmailUnconfirmed;
        }

        if (check == PasswordCheck.SuccessRehashNeeded)
        {
            user.SetPasswordHash(hasher.Hash(command.Password!));
        }

        // With a second factor the sign-in is not done: the failures stay counted until the second factor is given too,
        // so that the right password cannot reset the count of wrong codes.
        var secondFactors = await MfaService.MethodsAsync(users, user, cancellationToken).ConfigureAwait(false);
        if (secondFactors.Count == 0)
        {
            user.RecordSignIn(now);
        }

        return new SignedInUser(user.Id, user.Email, user.DisplayName, user.IsPlatformAdmin, secondFactors);
    }
}

/// <summary>Changes the signed-in user's password after checking the current one.</summary>
internal sealed class ChangePasswordHandler(IdentityDbContext users, IPasswordHasher hasher) : ICommandHandler<ChangePasswordCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ChangePasswordCommand command, CancellationToken cancellationToken)
    {
        var user = await users.Users.SingleOrDefaultAsync(candidate => candidate.Id == command.User, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        if (user.PasswordHash is not { } hash || hasher.Verify(hash, command.CurrentPassword ?? string.Empty) == PasswordCheck.Failed)
        {
            return IdentityErrors.PasswordMismatch;
        }

        user.SetPasswordHash(hasher.Hash(command.NewPassword));
        return true;
    }
}

/// <summary>Sends a reset link to an active account. The answer is the same whether or not the account exists.</summary>
internal sealed class RequestPasswordResetHandler(IdentityDbContext users, IEmailSender email, IdentityModuleOptions options, TimeProvider timeProvider) :
    ICommandHandler<RequestPasswordResetCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RequestPasswordResetCommand command, CancellationToken cancellationToken)
    {
        var normalised = EmailAddress.Normalise(command.Email);
        if (normalised.IsFailure)
        {
            return true;
        }

        var user = await users.Users.SingleOrDefaultAsync(candidate => candidate.Email == normalised.Value, cancellationToken).ConfigureAwait(false);
        if (user is null || user.Status != UserStatus.Active || !email.IsConfigured)
        {
            return true;
        }

        var now = timeProvider.GetUtcNow();
        var token = Tokens.New();
        users.Tokens.Add(new UserToken(Guid.CreateVersion7(now), user.Id, TokenPurpose.PasswordReset, Tokens.Hash(token), now + options.PasswordResetLifetime));
        var culture = CultureInfo.CurrentUICulture;
        var message = EmailTemplates.Render(
            EmailTemplates.Reset,
            user.Email,
            culture,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["minutes"] = options.PasswordResetLifetime.TotalMinutes.ToString("0", culture),
                ["link"] = Links.Of(options, "reset-password", token),
            });
        await email.SendAsync(message, cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Sets a new password with a reset token, once; every session of the user ends.</summary>
internal sealed class ResetPasswordHandler(IdentityDbContext users, IPasswordHasher hasher, TimeProvider timeProvider) : ICommandHandler<ResetPasswordCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ResetPasswordCommand command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = await TokenLookup.FindAsync(users, command.Token, TokenPurpose.PasswordReset, now, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return IdentityErrors.TokenInvalid;
        }

        var user = await users.Users.SingleAsync(candidate => candidate.Id == token.UserId, cancellationToken).ConfigureAwait(false);
        user.SetPasswordHash(hasher.Hash(command.NewPassword));
        token.Use(now);
        await foreach (var session in users.Sessions.Where(session => session.UserId == user.Id && session.RevokedAt == null).AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            session.Revoke(now);
        }

        return true;
    }
}

/// <summary>Confirms an email address with a confirmation token, once.</summary>
internal sealed class ConfirmEmailHandler(IdentityDbContext users, TimeProvider timeProvider) : ICommandHandler<ConfirmEmailCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ConfirmEmailCommand command, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var token = await TokenLookup.FindAsync(users, command.Token, TokenPurpose.EmailConfirmation, now, cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return IdentityErrors.TokenInvalid;
        }

        var user = await users.Users.SingleAsync(candidate => candidate.Id == token.UserId, cancellationToken).ConfigureAwait(false);
        user.ConfirmEmail();
        token.Use(now);
        return true;
    }
}

/// <summary>
/// Sends the confirmation email of an unconfirmed address again (FR-ID-004). The answer is the same whether or not
/// the account exists, is confirmed already, or email is configured.
/// </summary>
internal sealed class ResendConfirmationHandler(IdentityDbContext users, IEmailSender email, IdentityModuleOptions options, TimeProvider timeProvider) :
    ICommandHandler<ResendConfirmationCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ResendConfirmationCommand command, CancellationToken cancellationToken)
    {
        var normalised = EmailAddress.Normalise(command.Email);
        if (normalised.IsFailure || !email.IsConfigured)
        {
            return true;
        }

        var user = await users.Users.SingleOrDefaultAsync(candidate => candidate.Email == normalised.Value, cancellationToken).ConfigureAwait(false);
        if (user is null || user.Status != UserStatus.Active || user.EmailConfirmed)
        {
            return true;
        }

        await EmailConfirmation.SendAsync(users, email, options, user, timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Finds a usable token of a purpose by its hash.</summary>
internal static class TokenLookup
{
    public static async Task<UserToken?> FindAsync(IdentityDbContext users, string? token, TokenPurpose purpose, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var hash = Tokens.Hash(token);
        var found = await users.Tokens.SingleOrDefaultAsync(candidate => candidate.TokenHash == hash && candidate.Purpose == purpose, cancellationToken).ConfigureAwait(false);
        return found is not null && found.IsUsable(now) ? found : null;
    }
}

/// <summary>
/// Creates the first platform administrator, only while no user exists and only with the host's one-time code
/// (FR-ID-006). The address counts as confirmed: the operator typed it.
/// </summary>
internal sealed class BootstrapHandler(IdentityDbContext users, IPasswordHasher hasher, IBootstrapCode code, TimeProvider timeProvider) : ICommandHandler<BootstrapCommand, UserId>
{
    public async Task<Result<UserId>> HandleAsync(BootstrapCommand command, CancellationToken cancellationToken)
    {
        if (await users.Users.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return IdentityErrors.BootstrapUnavailable;
        }

        var normalised = EmailAddress.Normalise(command.Email);
        if (normalised.IsFailure)
        {
            return normalised.Error;
        }

        // The account is checked before the code is used up, so that a mistyped name does not cost the one code.
        var user = User.Create(UserId.New(new IdFactory(timeProvider)), normalised.Value, command.DisplayName, hasher.Hash(command.Password), isPlatformAdmin: true, timeProvider.GetUtcNow());
        if (user.IsFailure)
        {
            return user.Error;
        }

        if (!code.TryConsume(command.Code ?? string.Empty))
        {
            return IdentityErrors.BootstrapCodeInvalid;
        }

        user.Value.ConfirmEmail();
        users.Users.Add(user.Value);
        return user.Value.Id;
    }
}

/// <summary>The signed-in user's profile.</summary>
internal sealed class GetProfileHandler(IdentityDbContext users) : IQueryHandler<GetProfileQuery, ProfileResponse>
{
    public async Task<Result<ProfileResponse>> HandleAsync(GetProfileQuery query, CancellationToken cancellationToken)
    {
        var user = await users.Users.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == query.User, cancellationToken).ConfigureAwait(false);
        return user is null ? IdentityErrors.UserNotFound : Profiles.Of(user);
    }
}

/// <summary>Changes the signed-in user's name and preferences.</summary>
internal sealed class UpdateProfileHandler(IdentityDbContext users) : ICommandHandler<UpdateProfileCommand, ProfileResponse>
{
    public async Task<Result<ProfileResponse>> HandleAsync(UpdateProfileCommand command, CancellationToken cancellationToken)
    {
        var user = await users.Users.SingleOrDefaultAsync(candidate => candidate.Id == command.User, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return IdentityErrors.UserNotFound;
        }

        var changed = user.ChangeProfile(command.Change.DisplayName, command.Change.Locale, command.Change.TimeZone, command.Change.Theme);
        return changed.IsFailure ? changed.Error : Profiles.Of(user);
    }
}

internal static class Profiles
{
    public static ProfileResponse Of(User user) =>
        new(user.Id, user.Email, user.DisplayName, user.EmailConfirmed, user.IsPlatformAdmin, user.Preferences.Locale, user.Preferences.TimeZone, user.Preferences.Theme);
}

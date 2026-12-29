using System.Globalization;
using System.Net.Mail;
using System.Text.RegularExpressions;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Domain;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Identity.Domain;

using Result = Prism.Studio.Kernel.Result;
using ValidationError = Prism.Studio.Kernel.ValidationError;

/// <summary>Whether a user may sign in.</summary>
internal enum UserStatus
{
    /// <summary>The user may sign in.</summary>
    Active,

    /// <summary>An administrator disabled the user; sign-in is refused.</summary>
    Disabled,

    /// <summary>
    /// The user deleted the account (FR-ID-042): nothing can sign in or act as it, and the deletion job removes its
    /// personal data, after which the row holds only its id, as the author of what stays in shared workspaces.
    /// </summary>
    Deleted,
}

/// <summary>An email address in the one form the platform keeps: trimmed and in lower case.</summary>
internal static class EmailAddress
{
    /// <summary>The longest address accepted (RFC 5321).</summary>
    public const int MaximumLength = 254;

    /// <summary>The normalised address, or a validation error for the field.</summary>
    public static Kernel.Result<string> Normalise(string? email, string field = "email")
    {
        var trimmed = email?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumLength || !MailAddress.TryCreate(trimmed, out var parsed) || parsed.Address != trimmed || !trimmed.Contains('.', StringComparison.Ordinal))
        {
            return new ValidationError(field, "Enter a valid email address.");
        }

        return trimmed.ToLowerInvariant();
    }
}

/// <summary>How the user wants the product to look and speak.</summary>
/// <param name="Locale">A culture name, such as <c>en-GB</c>.</param>
/// <param name="TimeZone">An IANA time zone, such as <c>Europe/London</c>.</param>
/// <param name="Theme">One of <see cref="Themes"/>.</param>
internal sealed partial record UserPreferences(string Locale, string TimeZone, string Theme)
{
    /// <summary>The themes there are.</summary>
    public static readonly IReadOnlyList<string> Themes = ["system", "light", "dark"];

    /// <summary>
    /// What a new user starts with: a new instance each time, since the preferences are an owned entity, which EF Core
    /// tracks by instance; one instance shared by two users saved together left the second without preferences (D-R1-101).
    /// </summary>
    public static UserPreferences Default => new("en-GB", "UTC", "system");

    /// <summary>The preferences with the given members changed, each checked; null members are kept.</summary>
    public Kernel.Result<UserPreferences> With(string? locale, string? timeZone, string? theme)
    {
        var failures = new List<KeyValuePair<string, string>>();
        if (locale is not null && !IsLocale(locale))
        {
            failures.Add(new("locale", "Choose a known language and region, such as en-GB."));
        }

        if (timeZone is not null && !IsTimeZone(timeZone))
        {
            failures.Add(new("timeZone", "Choose an IANA time zone, such as Europe/London."));
        }

        if (theme is not null && !Themes.Contains(theme))
        {
            failures.Add(new("theme", "The theme is system, light or dark."));
        }

        return failures.Count > 0
            ? new ValidationError(failures)
            : new UserPreferences(locale ?? Locale, timeZone ?? TimeZone, theme ?? Theme);
    }

    // A language tag (BCP 47): a language, an optional script and an optional region, such as fr-FR or zh-Hant-TW. Studio runs with invariant
    // globalisation, which knows no culture's data, so the tag's form is what is checked (Prism-RAG asked the runtime's cultures).
    private static bool IsLocale(string name) => LocaleTag().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z]{2,3}(-[A-Za-z]{4})?(-([A-Za-z]{2}|[0-9]{3}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex LocaleTag();

    // A time zone the system knows, or an IANA name in its form (Area/Location): with invariant globalisation the system cannot turn IANA names
    // into Windows ones, and on Linux, where Studio runs in production, it reads them as they are.
    private static bool IsTimeZone(string id) => id == "UTC" || TimeZoneInfo.TryFindSystemTimeZoneById(id, out _) || IanaZone().IsMatch(id);

    [GeneratedRegex(@"^[A-Z][A-Za-z]+(/[A-Za-z0-9_+\-]+){1,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex IanaZone();
}

/// <summary>A registered user was created.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Email">The normalised email address.</param>
/// <param name="DisplayName">The name.</param>
/// <param name="IsPlatformAdmin">Whether the user administers the platform.</param>
/// <param name="OccurredAt">When.</param>
internal sealed record UserCreated(UserId UserId, string Email, string DisplayName, bool IsPlatformAdmin, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A deleted user's personal data was removed from the row.</summary>
/// <param name="UserId">The user.</param>
/// <param name="OccurredAt">When.</param>
internal sealed record UserErased(UserId UserId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// A person who can sign in. The email address is unique and normalised; the password exists only as a hash; a
/// run of failed sign-ins locks the account for a while; a disabled user cannot sign in at all.
/// </summary>
internal sealed class User : AggregateRoot<UserId>
{
    /// <summary>The longest display name.</summary>
    public const int MaximumDisplayNameLength = 100;

    private User(UserId id, string email, string displayName, bool isPlatformAdmin, DateTimeOffset now)
        : base(id)
    {
        Email = email;
        DisplayName = displayName;
        IsPlatformAdmin = isPlatformAdmin;
        CreatedAt = now;
        Preferences = UserPreferences.Default;
    }

    private User()
        : base(default)
    {
    }

    /// <summary>The normalised email address.</summary>
    public string Email { get; private set; } = string.Empty;

    /// <summary>The name shown to others.</summary>
    public string DisplayName { get; private set; } = string.Empty;

    /// <summary>The hash of the password, or null for an account that signs in elsewhere only.</summary>
    public string? PasswordHash { get; private set; }

    /// <summary>Whether the user may sign in.</summary>
    public UserStatus Status { get; private set; }

    /// <summary>Whether the user administers the platform.</summary>
    public bool IsPlatformAdmin { get; private set; }

    /// <summary>Whether the email address has been confirmed.</summary>
    public bool EmailConfirmed { get; private set; }

    /// <summary>How the user wants the product to look and speak.</summary>
    public UserPreferences Preferences { get; private set; } = UserPreferences.Default;

    /// <summary>The blob key of the avatar, if the user has one.</summary>
    public string? AvatarBlob { get; private set; }

    /// <summary>Sign-ins that failed since the last one that succeeded.</summary>
    public int FailedSignIns { get; private set; }

    /// <summary>Until when sign-in is refused after too many failures.</summary>
    public DateTimeOffset? LockedUntil { get; private set; }

    /// <summary>When the user was created.</summary>
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the user last signed in.</summary>
    public DateTimeOffset? LastSignInAt { get; private set; }

    /// <summary>The second factors other than passkeys (FR-ID-005): the authenticator app and the recovery codes.</summary>
    public MfaState Mfa { get; private set; } = MfaState.None;

    /// <summary>Creates a user with a password hash. The email must be normalised already.</summary>
    public static Kernel.Result<User> Create(UserId id, string normalisedEmail, string displayName, string passwordHash, bool isPlatformAdmin, DateTimeOffset now)
    {
        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumDisplayNameLength)
        {
            return new ValidationError("displayName", $"Enter a name of 1 to {MaximumDisplayNameLength} characters.");
        }

        var user = new User(id, normalisedEmail, name, isPlatformAdmin, now) { PasswordHash = passwordHash };
        user.AddDomainEvent(new UserCreated(id, normalisedEmail, name, isPlatformAdmin, now));
        return user;
    }

    /// <summary>
    /// Creates a user who signs in through an external provider only (FR-ID-003): no password, and the address counts as
    /// confirmed, since the provider verified it. The email must be normalised already.
    /// </summary>
    public static Kernel.Result<User> CreateExternal(UserId id, string normalisedEmail, string? displayName, DateTimeOffset now)
    {
        var name = displayName?.Trim() is { Length: > 0 } given ? given : normalisedEmail.Split('@')[0];
        name = name.Length > MaximumDisplayNameLength ? name[..MaximumDisplayNameLength] : name;
        var user = new User(id, normalisedEmail, name, isPlatformAdmin: false, now) { EmailConfirmed = true };
        user.AddDomainEvent(new UserCreated(id, normalisedEmail, name, false, now));
        return user;
    }

    /// <summary>The address a deleted user's row keeps, unique and in no one's use, so that the real address can register again.</summary>
    public static string ErasedEmail(UserId id) => $"deleted-{id.Value:N}@deleted.invalid";

    /// <summary>Whether the user may try to sign in now: active, and not locked.</summary>
    public bool CanSignIn(DateTimeOffset now) => Status == UserStatus.Active && (LockedUntil is null || LockedUntil <= now);

    /// <summary>The start of the window the failures are counted in.</summary>
    public DateTimeOffset? FailuresSince { get; private set; }

    /// <summary>Records a failed sign-in (L08, section 1.1): failures are counted in a window of <paramref name="window"/>; from the
    /// <paramref name="limit"/>th, each delays the next attempt, by a minute and then twice as long each time, up to <paramref name="maximum"/>.</summary>
    public void RecordFailedSignIn(DateTimeOffset now, int limit, TimeSpan maximum, TimeSpan? window = null)
    {
        var span = window ?? maximum;
        if (FailuresSince is not { } since || now - since > span)
        {
            FailuresSince = now;
            FailedSignIns = 0;
        }

        FailedSignIns++;
        if (FailedSignIns >= limit)
        {
            LockedUntil = now + SignInDelay(FailedSignIns - limit, maximum);
        }
    }

    /// <summary>The delay after the given number of failures beyond the limit: a minute, doubling, up to the maximum.</summary>
    public static TimeSpan SignInDelay(int beyond, TimeSpan maximum)
    {
        var minutes = Math.Pow(2, Math.Clamp(beyond, 0, 20));
        return TimeSpan.FromMinutes(Math.Min(minutes, maximum.TotalMinutes));
    }

    /// <summary>Records a successful sign-in.</summary>
    public void RecordSignIn(DateTimeOffset now)
    {
        FailedSignIns = 0;
        FailuresSince = null;
        LockedUntil = null;
        LastSignInAt = now;
    }

    /// <summary>Replaces the password hash, after a reset, a change or an upgrade of the hashing.</summary>
    public void SetPasswordHash(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);
        PasswordHash = hash;
        FailedSignIns = 0;
        LockedUntil = null;
    }

    /// <summary>Marks the email address confirmed.</summary>
    public void ConfirmEmail() => EmailConfirmed = true;

    /// <summary>Stops the user from signing in.</summary>
    public void Disable() => Status = UserStatus.Disabled;

    /// <summary>Marks the account deleted (FR-ID-042): nothing signs in or acts as it from now on.</summary>
    public void MarkDeleted() => Status = UserStatus.Deleted;

    /// <summary>
    /// Removes the personal data of a deleted account from the row: the address, the name, the password, the avatar and
    /// the preferences. The id stays, as the author of what remains in shared workspaces.
    /// </summary>
    public void Erase(DateTimeOffset now)
    {
        Status = UserStatus.Deleted;
        Email = ErasedEmail(Id);
        DisplayName = "Deleted user";
        PasswordHash = null;
        AvatarBlob = null;
        EmailConfirmed = false;
        IsPlatformAdmin = false;
        Preferences = UserPreferences.Default;
        FailedSignIns = 0;
        LockedUntil = null;
        LastSignInAt = null;
        Mfa = MfaState.None;
        AddDomainEvent(new UserErased(Id, now));
    }

    /// <summary>Starts setting up an authenticator app with a secret, by its reference; the reference of one started before is returned, to delete.</summary>
    public string? BeginTotp(string secretReference, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secretReference);
        var previous = Mfa.PendingTotpSecret;
        Mfa = Mfa with { PendingTotpSecret = secretReference, PendingTotpStartedAt = now };
        return previous;
    }

    /// <summary>
    /// Turns the secret being set up into the authenticator app, its first code accepted in the step given; the reference
    /// of an app set up before is returned, to delete.
    /// </summary>
    public string? EnableTotp(long step, DateTimeOffset now)
    {
        var pending = Mfa.PendingTotpSecret ?? throw new InvalidOperationException("No authenticator app is being set up.");
        var previous = Mfa.TotpSecret;
        Mfa = Mfa with { TotpSecret = pending, TotpEnabledAt = now, TotpLastStep = step, PendingTotpSecret = null, PendingTotpStartedAt = null };
        return previous;
    }

    /// <summary>Records the step of an accepted code, so that the code is not accepted again.</summary>
    public void UseTotpStep(long step) => Mfa = Mfa with { TotpLastStep = step };

    /// <summary>Removes the authenticator app; the references of its secret and of one being set up are returned, to delete.</summary>
    public IReadOnlyList<string> DisableTotp()
    {
        string?[] references = [Mfa.TotpSecret, Mfa.PendingTotpSecret];
        Mfa = Mfa with { TotpSecret = null, TotpEnabledAt = null, TotpLastStep = null, PendingTotpSecret = null, PendingTotpStartedAt = null };
        return [.. references.OfType<string>()];
    }

    /// <summary>Replaces the recovery codes with new ones, by their hashes.</summary>
    public void IssueRecoveryCodes(IReadOnlyList<string> hashes, DateTimeOffset now) => Mfa = Mfa with { RecoveryCodes = [.. hashes], RecoveryCodesIssuedAt = now };

    /// <summary>Uses up the recovery code of the hash: true when it was one not used yet.</summary>
    public bool UseRecoveryCode(string hash)
    {
        if (!Mfa.RecoveryCodes.Contains(hash, StringComparer.Ordinal))
        {
            return false;
        }

        Mfa = Mfa with { RecoveryCodes = [.. Mfa.RecoveryCodes.Where(code => !string.Equals(code, hash, StringComparison.Ordinal))] };
        return true;
    }

    /// <summary>Removes every second factor but passkeys, which are rows of their own; the secret references are returned, to delete.</summary>
    public IReadOnlyList<string> ClearMfa()
    {
        var references = DisableTotp();
        Mfa = MfaState.None;
        return references;
    }

    /// <summary>Records a second factor that failed, as a failed sign-in, which counts towards the lockout.</summary>
    public void RecordFailedSecondFactor(DateTimeOffset now, int limit, TimeSpan lockout) => RecordFailedSignIn(now, limit, lockout);

    /// <summary>Changes the address, which the caller has normalised and found free (an identity provider's provisioning, FR-ID-007).</summary>
    public void ChangeEmail(string normalisedEmail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalisedEmail);
        Email = normalisedEmail;
    }

    /// <summary>Changes the display name, from an identity provider's provisioning (FR-ID-007).</summary>
    public Result ChangeDisplayName(string displayName)
    {
        var name = displayName?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumDisplayNameLength)
        {
            return new ValidationError("displayName", $"Enter a name of 1 to {MaximumDisplayNameLength} characters.");
        }

        DisplayName = name;
        return Result.Success();
    }

    /// <summary>Lets the user sign in again.</summary>
    public void Enable()
    {
        Status = UserStatus.Active;
        FailedSignIns = 0;
        LockedUntil = null;
    }

    /// <summary>Makes the user a platform administrator, or no longer one (FR-ADM-001).</summary>
    public void SetPlatformAdmin(bool isPlatformAdmin) => IsPlatformAdmin = isPlatformAdmin;

    /// <summary>Marks the address confirmed by an administrator who created the account.</summary>
    public void ConfirmByAdministrator() => EmailConfirmed = true;

    /// <summary>Changes the display name and the preferences; each given value is checked.</summary>
    public Result ChangeProfile(string? displayName, string? locale, string? timeZone, string? theme)
    {
        var preferences = Preferences.With(locale, timeZone, theme);
        var name = displayName?.Trim();
        if (name is not null && name.Length is 0 or > MaximumDisplayNameLength)
        {
            return new ValidationError("displayName", $"Enter a name of 1 to {MaximumDisplayNameLength} characters.");
        }

        if (preferences.IsFailure)
        {
            return preferences.Error;
        }

        DisplayName = name ?? DisplayName;
        Preferences = preferences.Value;
        return Result.Success();
    }
}

/// <summary>What an emailed token is for.</summary>
internal enum TokenPurpose
{
    /// <summary>Setting a new password.</summary>
    PasswordReset,

    /// <summary>Confirming the email address.</summary>
    EmailConfirmation,
}

/// <summary>A single-use, expiring token sent by email. Only its hash is kept.</summary>
internal sealed class UserToken
{
    public UserToken(Guid id, UserId userId, TokenPurpose purpose, string tokenHash, DateTimeOffset expiresAt)
    {
        Id = id;
        UserId = userId;
        Purpose = purpose;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }

    public UserId UserId { get; private set; }

    public TokenPurpose Purpose { get; private set; }

    /// <summary>The SHA-256 of the token, as hex.</summary>
    public string TokenHash { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    /// <summary>Whether the token can be used now.</summary>
    public bool IsUsable(DateTimeOffset now) => UsedAt is null && ExpiresAt > now;

    /// <summary>Uses the token up.</summary>
    public void Use(DateTimeOffset now) => UsedAt = now;
}

/// <summary>A signed-in session on the server: the cookie holds only its key, whose hash is the session's id.</summary>
internal sealed class UserSession
{
    public UserSession(string id, UserId userId, byte[] ticket, DateTimeOffset now, DateTimeOffset expiresAt, DateTimeOffset absoluteExpiresAt)
    {
        Id = id;
        UserId = userId;
        Ticket = ticket;
        CreatedAt = now;
        LastSeenAt = now;
        ExpiresAt = expiresAt;
        AbsoluteExpiresAt = absoluteExpiresAt;
    }

    private UserSession()
    {
        Id = string.Empty;
        Ticket = [];
    }

    /// <summary>The SHA-256 of the cookie's key, as hex, so that a copy of the table opens no session.</summary>
    public string Id { get; private set; }

    public UserId UserId { get; private set; }

    /// <summary>The serialised authentication ticket.</summary>
    public byte[] Ticket { get; set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    /// <summary>When the session ends if it is not used: it slides with use, up to <see cref="AbsoluteExpiresAt"/>.</summary>
    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>When the session ends however it is used.</summary>
    public DateTimeOffset AbsoluteExpiresAt { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>The browser's agent the session was opened from, cut to 300 characters (L08, section 1.1).</summary>
    public string? Agent { get; init; }

    /// <summary>The address the session was opened from.</summary>
    public string? Address { get; init; }

    /// <summary>Whether the session is valid now.</summary>
    public bool IsValid(DateTimeOffset now) => RevokedAt is null && now < ExpiresAt && now < AbsoluteExpiresAt;

    /// <summary>Extends the session after use, never past its absolute end.</summary>
    public void Touch(DateTimeOffset now, TimeSpan sliding)
    {
        LastSeenAt = now;
        var next = now + sliding;
        ExpiresAt = next < AbsoluteExpiresAt ? next : AbsoluteExpiresAt;
    }

    /// <summary>Ends the session.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;
}

/// <summary>An identity of the user at an external provider (FR-ID-003): the provider's id and its subject for the user.</summary>
internal sealed class UserLogin(Guid id, UserId userId, string provider, string providerSubject)
{
    public Guid Id { get; private set; } = id;

    public UserId UserId { get; private set; } = userId;

    public string Provider { get; private set; } = provider;

    public string ProviderSubject { get; private set; } = providerSubject;
}

using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Identity.Application;
using PrismRag.Identity.Contracts;
using PrismRag.Identity.Domain;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Infrastructure;

/// <summary>The persistence module of identity: its history table is <c>__migrations_identity</c>.</summary>
internal sealed class IdentityPersistence : IPersistenceModule
{
    public static string Name => "identity";
}

/// <summary>
/// The identity module's tables: <c>users</c>, <c>user_logins</c>, <c>user_tokens</c>, <c>user_sessions</c>,
/// <c>workspaces</c>, <c>workspace_members</c>, <c>invitations</c>, <c>api_keys</c> and <c>embed_tokens</c>; and
/// <c>user_passkeys</c>, <c>scim_tokens</c>, <c>scim_users</c>, <c>groups</c>, <c>group_members</c> and
/// <c>group_workspace_roles</c> (WP-10.1); <c>resource_grants</c> (WP-10.2).
/// </summary>
internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options) : ModuleDbContext<IdentityPersistence>(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<UserLogin> Logins => Set<UserLogin>();

    public DbSet<UserToken> Tokens => Set<UserToken>();

    public DbSet<UserSession> Sessions => Set<UserSession>();

    public DbSet<Workspace> Workspaces => Set<Workspace>();

    public DbSet<Membership> Memberships => Set<Membership>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<EmbedToken> EmbedTokens => Set<EmbedToken>();

    public DbSet<UserPasskey> Passkeys => Set<UserPasskey>();

    public DbSet<ScimToken> ScimTokens => Set<ScimToken>();

    public DbSet<ProvisionedUser> ProvisionedUsers => Set<ProvisionedUser>();

    public DbSet<Group> Groups => Set<Group>();

    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();

    public DbSet<GroupWorkspaceRole> GroupRoles => Set<GroupWorkspaceRole>();

    public DbSet<ResourceGrant> ResourceGrants => Set<ResourceGrant>();

    /// <summary>The hosts' Data Protection key ring, which Data Protection reads and writes through <see cref="HostKeyRing"/>.</summary>
    public DbSet<HostDataProtectionKey> HostDataProtectionKeys => Set<HostDataProtectionKey>();

    // The citext extension the email column needs is created by the infrastructure module's migration, which runs first.
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("users");
        builder.HasKey(user => user.Id);
        builder.Ignore(user => user.DomainEvents);
        builder.Property(user => user.Email).HasColumnType("citext").HasMaxLength(EmailAddress.MaximumLength);
        builder.HasIndex(user => user.Email).IsUnique();
        builder.Property(user => user.DisplayName).HasMaxLength(User.MaximumDisplayNameLength);
        builder.Property(user => user.PasswordHash).HasMaxLength(500);
        builder.Property(user => user.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(user => user.AvatarBlob).HasMaxLength(1024);
        builder.OwnsOne(user => user.Preferences, preferences =>
        {
            preferences.Property(value => value.Locale).HasColumnName("locale").HasMaxLength(35);
            preferences.Property(value => value.TimeZone).HasColumnName("time_zone").HasMaxLength(64);
            preferences.Property(value => value.Theme).HasColumnName("theme").HasMaxLength(10);
        });

        // The second factors (FR-ID-005) as one JSON document: secret references and hashes only.
        builder.Property(user => user.Mfa).HasColumnName("mfa_state").HasColumnType("jsonb").HasConversion(JsonColumn.Converter<MfaState>(), JsonColumn.Comparer<MfaState>());
    }
}

/// <summary>A value kept as a JSON document, compared by its JSON.</summary>
internal static class JsonColumn
{
    private static readonly System.Text.Json.JsonSerializerOptions _json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<T, string> Converter<T>()
        where T : class =>
        new(value => System.Text.Json.JsonSerializer.Serialize(value, _json), text => System.Text.Json.JsonSerializer.Deserialize<T>(text, _json)!);

    public static Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<T> Comparer<T>()
        where T : class =>
        new(
            (left, right) => System.Text.Json.JsonSerializer.Serialize(left, _json) == System.Text.Json.JsonSerializer.Serialize(right, _json),
            value => System.Text.Json.JsonSerializer.Serialize(value, _json).GetHashCode(StringComparison.Ordinal),
            value => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(value, _json), _json)!);
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class UserPasskeyConfiguration : IEntityTypeConfiguration<UserPasskey>
{
    public void Configure(EntityTypeBuilder<UserPasskey> builder)
    {
        builder.ToTable("user_passkeys");
        builder.HasKey(passkey => passkey.Id);
        builder.Property(passkey => passkey.Id).ValueGeneratedNever();

        // A credential id is at most 1023 bytes (WebAuthn level 3, section 5.1).
        builder.Property(passkey => passkey.CredentialId).HasMaxLength(1024);
        builder.HasIndex(passkey => passkey.CredentialId).IsUnique();
        builder.HasIndex(passkey => passkey.UserId);
        builder.Property(passkey => passkey.Name).HasMaxLength(UserPasskey.MaximumNameLength);
        builder.HasOne<User>().WithMany().HasForeignKey(passkey => passkey.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class UserLoginConfiguration : IEntityTypeConfiguration<UserLogin>
{
    public void Configure(EntityTypeBuilder<UserLogin> builder)
    {
        builder.ToTable("user_logins");
        builder.HasKey(login => login.Id);
        builder.Property(login => login.Provider).HasMaxLength(100);
        builder.Property(login => login.ProviderSubject).HasMaxLength(300);
        builder.HasIndex(login => new { login.Provider, login.ProviderSubject }).IsUnique();
        builder.HasIndex(login => login.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(login => login.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<UserToken>
{
    public void Configure(EntityTypeBuilder<UserToken> builder)
    {
        builder.ToTable("user_tokens");
        builder.HasKey(token => token.Id);
        builder.Property(token => token.Purpose).HasConversion<string>().HasMaxLength(30);
        builder.Property(token => token.TokenHash).HasMaxLength(64);
        builder.HasIndex(token => token.TokenHash).IsUnique();
        builder.HasIndex(token => token.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(token => token.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions");
        builder.HasKey(session => session.Id);
        builder.Property(session => session.Id).HasMaxLength(64);
        builder.HasIndex(session => session.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(session => session.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

/// <summary>
/// The framework's password hasher (<see cref="PasswordHasher{TUser}"/>: PBKDF2 with HMAC-SHA512, a random salt
/// per password), with the iteration count raised above the framework's default. A hash of fewer iterations or an
/// older format verifies and is reported as needing a rehash, which the sign-in then does.
/// </summary>
internal sealed class FrameworkPasswordHasher : Application.IPasswordHasher
{
    /// <summary>The iterations of PBKDF2-HMAC-SHA512, as OWASP recommends for it.</summary>
    public const int Iterations = 210_000;

    private readonly PasswordHasher<User> _hasher;

    public FrameworkPasswordHasher(int iterations = Iterations) =>
        _hasher = new PasswordHasher<User>(Options.Create(new PasswordHasherOptions { CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3, IterationCount = iterations }));

    public string Hash(string password) => _hasher.HashPassword(null!, password);

    public PasswordCheck Verify(string hash, string password) => _hasher.VerifyHashedPassword(null!, hash, password) switch
    {
        PasswordVerificationResult.Success => PasswordCheck.Success,
        PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
        _ => PasswordCheck.Failed,
    };
}

/// <summary>
/// Keeps the cookie's authentication ticket on the server (design document 07, section 2), so that a session can be
/// revoked: the cookie carries only a random key, and the table only the key's hash. A session slides with use up
/// to its absolute end; a revoked or expired session is not found. Database work runs in a scope of its own.
/// </summary>
/// <remarks>
/// The requests of one browser session run at once, and each may renew the session, renew its ticket or end it. A save
/// that meets the row another request has just saved (its row version changed) reads the session again and decides on
/// what it holds now: a renewal that another request made already is not made again, nor is it an error, and a ticket's
/// renewal or a sign-out is applied to the session as it now is (found by WP-10.4, whose concurrent requests of one
/// session failed with a server error).
/// </remarks>
internal sealed class SessionStore(IServiceScopeFactory scopes, IdentityModuleOptions options, TimeProvider timeProvider) : ITicketStore
{
    // A used session is written back at most this often, not on every request.
    private static readonly TimeSpan _touchInterval = TimeSpan.FromMinutes(1);

    // How many times a change that met another request's save is tried again on the session as it now is.
    private const int SaveAttempts = 5;

    public Task<string> StoreAsync(AuthenticationTicket ticket) => StoreAsync(ticket, CancellationToken.None);

    public async Task<string> StoreAsync(AuthenticationTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var user = UserId.Parse(ticket.Principal.FindFirst(PrismRagClaimTypes.UserId)!.Value);
        var key = Tokens.New();
        var now = timeProvider.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        context.Sessions.Add(new UserSession(Tokens.Hash(key), user, TicketSerializer.Default.Serialize(ticket), now, now + options.SessionSlidingExpiration, now + options.SessionAbsoluteExpiration));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return key;
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket) => RenewAsync(key, ticket, CancellationToken.None);

    public async Task RenewAsync(string key, AuthenticationTicket ticket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        var serialized = TicketSerializer.Default.Serialize(ticket);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        for (var attempt = 1; session is not null && session.IsValid(timeProvider.GetUtcNow()); attempt++)
        {
            session.Ticket = serialized;
            if (await TrySaveAsync(context, attempt, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            session = await ReloadAsync(context, session, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, CancellationToken.None);

    public async Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        for (var attempt = 1; session is not null && session.IsValid(now) && now - session.LastSeenAt >= _touchInterval; attempt++)
        {
            session.Touch(now, options.SessionSlidingExpiration);
            if (await TrySaveAsync(context, attempt, cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            // Another request saved the session first. When it renewed it, there is nothing left to do; when it ended
            // it, the session is not found.
            session = await ReloadAsync(context, session, cancellationToken).ConfigureAwait(false);
        }

        return session is null || !session.IsValid(now) ? null : TicketSerializer.Default.Deserialize(session.Ticket);
    }

    public Task RemoveAsync(string key) => RemoveAsync(key, CancellationToken.None);

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        for (var attempt = 1; session is not null && session.RevokedAt is null; attempt++)
        {
            session.Revoke(timeProvider.GetUtcNow());
            if (await TrySaveAsync(context, attempt, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            session = await ReloadAsync(context, session, cancellationToken).ConfigureAwait(false);
        }
    }

    // Saves; false when another request saved the session since it was read, while attempts remain.
    private static async Task<bool> TrySaveAsync(IdentityDbContext context, int attempt, CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException) when (attempt < SaveAttempts)
        {
            return false;
        }
    }

    // The session as it now is; null when it was deleted meanwhile.
    private static async Task<UserSession?> ReloadAsync(IdentityDbContext context, UserSession session, CancellationToken cancellationToken)
    {
        var entry = context.Entry(session);
        await entry.ReloadAsync(cancellationToken).ConfigureAwait(false);
        return entry.State == EntityState.Detached ? null : session;
    }
}

/// <summary>
/// The one-time bootstrap code. At start-up, while no user exists, the API host makes one (or takes the configured
/// one) and writes it to its log at warning level, for the operator to use once (design document 07, section 2).
/// </summary>
internal sealed partial class BootstrapCode(IServiceScopeFactory scopes, IdentityModuleOptions options, ILogger<BootstrapCode> logger) : IBootstrapCode, IHostedService
{
    private string? _code;

    public bool TryConsume(string code)
    {
        var current = Volatile.Read(ref _code);
        if (current is null || code is null)
        {
            return false;
        }

        var matches = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(current), Encoding.UTF8.GetBytes(code));
        return matches && Interlocked.CompareExchange(ref _code, null, current) == current;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
        {
            return;
        }

        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        if (await context.Users.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var code = string.IsNullOrWhiteSpace(options.BootstrapCode) ? Tokens.New() : options.BootstrapCode;
        Volatile.Write(ref _code, code);
        LogBootstrap(logger, code);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "No user exists yet. Create the first administrator with the bootstrap code {BootstrapCode} at POST /api/v1/auth/bootstrap. The code works once.")]
    private static partial void LogBootstrap(ILogger logger, string bootstrapCode);
}

/// <summary>Sends email over SMTP with the configured server.</summary>
internal sealed class SmtpEmailSender(IdentityModuleOptions options) : IEmailSender
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Smtp.Host) && !string.IsNullOrWhiteSpace(options.Smtp.From);

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var client = new SmtpClient(options.Smtp.Host, options.Smtp.Port) { EnableSsl = options.Smtp.EnableSsl };
        if (options.Smtp.UserName is { Length: > 0 } user)
        {
            client.Credentials = new NetworkCredential(user, options.Smtp.Password);
        }

        using var mail = new MailMessage(options.Smtp.From!, message.To, message.Subject, message.Body);
        await client.SendMailAsync(mail, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Turns the module's domain events into the integration events others may know of.</summary>
internal sealed class IdentityEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        // A workspace's own events are published in it, so that their consumers act in that workspace.
        switch (domainEvent)
        {
            case UserCreated created:
                yield return OutgoingEvent.Of(new UserRegistered(created.UserId, created.Email, created.DisplayName, created.IsPlatformAdmin));
                break;
            case UserErased erased:
                yield return OutgoingEvent.Of(new UserDeleted(erased.UserId));
                break;
            case WorkspaceOpened opened:
                yield return OutgoingEvent.Of(new WorkspaceCreated(opened.WorkspaceId, opened.Name, opened.Owner, opened.IsPersonal), opened.WorkspaceId);
                break;
            case WorkspaceClosed closed:
                yield return OutgoingEvent.Of(new WorkspaceDeletionRequested(closed.WorkspaceId), closed.WorkspaceId);
                break;
            case MemberAdded added:
                yield return OutgoingEvent.Of(new MemberJoined(added.WorkspaceId, added.UserId, added.Role.ToWireName()), added.WorkspaceId);
                break;
            case MemberDropped dropped:
                yield return OutgoingEvent.Of(new MemberRemoved(dropped.WorkspaceId, dropped.UserId), dropped.WorkspaceId);
                break;
            case MemberRoleSet set:
                yield return OutgoingEvent.Of(new MemberRoleChanged(set.WorkspaceId, set.UserId, set.Previous.ToWireName(), set.Role.ToWireName()), set.WorkspaceId);
                break;
        }
    }
}

/// <summary>The cookie of a signed-in session, as the module sets it.</summary>
internal static class SessionCookie
{
    public const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    public const string Name = "prismrag_session";
}

/// <summary>Finds the server-side session a request's cookie names.</summary>
internal static class SessionCookies
{
    // The claim in which the cookie handler keeps the session store's key (CookieAuthenticationHandler.SessionIdClaim).
    private const string SessionIdClaim = "Microsoft.AspNetCore.Authentication.Cookies-SessionId";

    /// <summary>The id of the session the request's cookie names (the hash of its key), or null without one.</summary>
    public static string? CurrentSessionId(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = context.RequestServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(SessionCookie.Scheme);
        var cookie = options.CookieManager.GetRequestCookie(context, options.Cookie.Name ?? SessionCookie.Name);
        var key = cookie is null ? null : options.TicketDataFormat.Unprotect(cookie)?.Principal.FindFirst(SessionIdClaim)?.Value;
        return key is null ? null : Tokens.Hash(key);
    }
}

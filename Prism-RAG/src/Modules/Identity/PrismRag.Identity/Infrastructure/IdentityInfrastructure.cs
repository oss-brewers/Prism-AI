using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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
/// <c>workspaces</c>, <c>workspace_members</c>, <c>invitations</c>, <c>api_keys</c> and <c>embed_tokens</c>.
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
internal sealed class SessionStore(IServiceScopeFactory scopes, IdentityModuleOptions options, TimeProvider timeProvider) : ITicketStore
{
    // A used session is written back at most this often, not on every request.
    private static readonly TimeSpan _touchInterval = TimeSpan.FromMinutes(1);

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
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        if (session is not null && session.IsValid(timeProvider.GetUtcNow()))
        {
            session.Ticket = TicketSerializer.Default.Serialize(ticket);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, CancellationToken.None);

    public async Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow();
        if (session is null || !session.IsValid(now))
        {
            return null;
        }

        if (now - session.LastSeenAt >= _touchInterval)
        {
            session.Touch(now, options.SessionSlidingExpiration);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return TicketSerializer.Default.Deserialize(session.Ticket);
    }

    public Task RemoveAsync(string key) => RemoveAsync(key, CancellationToken.None);

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var session = await context.Sessions.SingleOrDefaultAsync(candidate => candidate.Id == Tokens.Hash(key), cancellationToken).ConfigureAwait(false);
        if (session is not null)
        {
            session.Revoke(timeProvider.GetUtcNow());
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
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

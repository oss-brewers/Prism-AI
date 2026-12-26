using PrismRag.Abstractions.Access;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Infrastructure;

/// <summary>Roles as the tables keep them: by their wire names.</summary>
internal static class RoleColumn
{
    public static WorkspaceRole Parse(string name) =>
        WorkspaceRoles.TryParse(name, out var role) ? role : throw new InvalidDataException($"'{name}' is not a workspace role.");
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class WorkspaceConfiguration : IEntityTypeConfiguration<Workspace>
{
    public void Configure(EntityTypeBuilder<Workspace> builder)
    {
        builder.ToTable("workspaces");
        builder.HasKey(workspace => workspace.Id);
        builder.Ignore(workspace => workspace.DomainEvents);
        builder.Property(workspace => workspace.Name).HasMaxLength(Workspace.MaximumNameLength);
        builder.Property(workspace => workspace.Settings).HasColumnType("jsonb").HasConversion(JsonColumn.Converter<WorkspaceSettings>(), JsonColumn.Comparer<WorkspaceSettings>());
        builder.HasOne<User>().WithMany().HasForeignKey(workspace => workspace.OwnerUserId).OnDelete(DeleteBehavior.Restrict);

        // One personal workspace per user (FR-ID-010), among those not deleted.
        builder.HasIndex(workspace => workspace.OwnerUserId).IsUnique().HasFilter("is_personal AND deleted_at IS NULL").HasDatabaseName("ix_workspaces_personal_owner");
        builder.HasMany(workspace => workspace.Members).WithOne().HasForeignKey(member => member.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(workspace => workspace.Invitations).WithOne().HasForeignKey(invitation => invitation.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(workspace => workspace.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(workspace => workspace.Invitations).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> builder)
    {
        builder.ToTable("workspace_members");
        builder.HasKey(member => member.Id);

        // The id is made in the application; a membership reached through its workspace with an id is a new row.
        builder.Property(member => member.Id).ValueGeneratedNever();
        builder.Property(member => member.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.Property(member => member.Source).HasConversion<string>().HasMaxLength(10);
        builder.HasIndex(member => new { member.WorkspaceId, member.UserId }).IsUnique();
        builder.HasIndex(member => member.UserId);
        builder.HasOne<User>().WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

[EntityConfigurationFor(typeof(IdentityDbContext))]
internal sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        builder.ToTable("invitations");
        builder.HasKey(invitation => invitation.Id);
        builder.Property(invitation => invitation.Id).ValueGeneratedNever();
        builder.Property(invitation => invitation.Email).HasColumnType("citext").HasMaxLength(EmailAddress.MaximumLength);
        builder.Property(invitation => invitation.Role).HasConversion(role => role.ToWireName(), name => RoleColumn.Parse(name)).HasMaxLength(10);
        builder.Property(invitation => invitation.Status).HasConversion<string>().HasMaxLength(10);
        builder.Property(invitation => invitation.TokenHash).HasMaxLength(64);
        builder.HasIndex(invitation => invitation.TokenHash).IsUnique();
        builder.HasIndex(invitation => new { invitation.WorkspaceId, invitation.Status });
    }
}

/// <summary>
/// The lookup of memberships that workspace resolution and authorization use, cached for a minute. A change of
/// membership evicts the user's entries: on this host when it is saved, and on every host by the notification
/// the save sends (<see cref="MembershipChangeListener"/>), so that a removed member loses access with the next
/// request. A lookup that raced an eviction does not keep what it read.
/// </summary>
internal sealed class MembershipLookup(IServiceScopeFactory scopes, TimeProvider timeProvider) : IMembershipLookup
{
    /// <summary>How long an entry is kept when no change evicts it.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    // Past this many entries the cache starts again, so that it cannot grow without bound.
    private const int MaximumEntries = 10_000;

    private readonly ConcurrentDictionary<(UserId User, WorkspaceId Workspace), (WorkspaceRole? Role, DateTimeOffset Until)> _roles = new();
    private readonly ConcurrentDictionary<UserId, (WorkspaceId? Workspace, DateTimeOffset Until)> _personal = new();
    private readonly ConcurrentDictionary<(UserId User, WorkspaceId Workspace), (bool Required, bool Enrolled, DateTimeOffset Until)> _mfa = new();
    private long _generation;

    /// <summary>How many lookups went to the database, for tests.</summary>
    public int Reads => (int)Interlocked.Read(ref _reads);

    private long _reads;

    public async Task<WorkspaceRole?> RoleOfAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (_roles.TryGetValue((user, workspace), out var cached) && cached.Until > now)
        {
            return cached.Role;
        }

        var generation = Interlocked.Read(ref _generation);
        Interlocked.Increment(ref _reads);
        WorkspaceRole? role;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            role = await context.Memberships.AsNoTracking()
                .Where(member => member.UserId == user && member.WorkspaceId == workspace)
                .Select(member => (WorkspaceRole?)member.Role)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        Keep(generation, () => _roles[(user, workspace)] = (role, now + Lifetime));
        return role;
    }

    public async Task<WorkspaceId?> PersonalWorkspaceOfAsync(UserId user, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (_personal.TryGetValue(user, out var cached) && cached.Until > now)
        {
            return cached.Workspace;
        }

        var generation = Interlocked.Read(ref _generation);
        Interlocked.Increment(ref _reads);
        WorkspaceId? personal;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            personal = await context.Workspaces.AsNoTracking()
                .Where(workspace => workspace.OwnerUserId == user && workspace.IsPersonal && workspace.DeletedAt == null)
                .Select(workspace => (WorkspaceId?)workspace.Id)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        Keep(generation, () => _personal[user] = (personal, now + Lifetime));
        return personal;
    }

    /// <summary>
    /// Whether the workspace requires a second factor (FR-ID-005) and, when it does, whether the user has one: an
    /// authenticator app or a passkey. Cached as roles are, and evicted with the user.
    /// </summary>
    public async Task<(bool Required, bool Enrolled)> MfaOfAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (_mfa.TryGetValue((user, workspace), out var cached) && cached.Until > now)
        {
            return (cached.Required, cached.Enrolled);
        }

        var generation = Interlocked.Read(ref _generation);
        Interlocked.Increment(ref _reads);
        bool required, enrolled = false;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var settings = await context.Workspaces.AsNoTracking().Where(candidate => candidate.Id == workspace).Select(candidate => candidate.Settings).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            required = settings?.RequireMfa == true;
            if (required)
            {
                var state = await context.Users.AsNoTracking().Where(candidate => candidate.Id == user).Select(candidate => candidate.Mfa).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                enrolled = state?.TotpEnabled == true || await context.Passkeys.AnyAsync(passkey => passkey.UserId == user, cancellationToken).ConfigureAwait(false);
            }
        }

        Keep(generation, () => _mfa[(user, workspace)] = (required, enrolled, now + Lifetime));
        return (required, enrolled);
    }

    /// <summary>Forgets what is cached of a user.</summary>
    public void Evict(UserId user)
    {
        Interlocked.Increment(ref _generation);
        _personal.TryRemove(user, out _);
        foreach (var key in _roles.Keys.Where(key => key.User == user))
        {
            _roles.TryRemove(key, out _);
        }

        foreach (var key in _mfa.Keys.Where(key => key.User == user))
        {
            _mfa.TryRemove(key, out _);
        }
    }

    /// <summary>Forgets everything, as after a lost notification connection, when evictions may have been missed.</summary>
    public void Clear()
    {
        Interlocked.Increment(ref _generation);
        _roles.Clear();
        _personal.Clear();
        _mfa.Clear();
    }

    private void Keep(long generation, Action store)
    {
        if (_roles.Count + _personal.Count + _mfa.Count >= MaximumEntries)
        {
            Clear();
            return;
        }

        // An eviction since the read began may have been for this very entry: the value read is not kept.
        if (Interlocked.Read(ref _generation) == generation)
        {
            store();
        }
    }
}

/// <summary>
/// After a save of the identity context that changed memberships, personal workspaces, a workspace's second-factor
/// requirement or a user's second factors, evicts the users
/// concerned from this host's <see cref="MembershipLookup"/> and notifies <see cref="MembershipChannel.Name"/>,
/// so that every host evicts them too. The notification is sent in the save's transaction, so it arrives when
/// the change is committed and not before.
/// </summary>
internal sealed class MembershipChangeInterceptor(MembershipLookup lookup) : SaveChangesInterceptor, IModuleInterceptor<IdentityDbContext>
{
    private readonly ConditionalWeakTable<DbContext, HashSet<UserId>> _changed = [];

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData?.Context);
        return base.SavingChanges(eventData!, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Collect(eventData?.Context);
        return base.SavingChangesAsync(eventData!, result, cancellationToken);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData?.Context is { } context && Take(context) is { } users)
        {
            foreach (var payload in MembershipChannel.Payloads(users))
            {
                context.Database.ExecuteSqlRaw(PostgresDialect.Instance.Notify("channel", "payload"), MembershipChannel.Parameters(payload));
            }
        }

        return base.SavedChanges(eventData!, result);
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData?.Context is { } context && Take(context) is { } users)
        {
            foreach (var payload in MembershipChannel.Payloads(users))
            {
                await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), MembershipChannel.Parameters(payload), cancellationToken).ConfigureAwait(false);
            }
        }

        return await base.SavedChangesAsync(eventData!, result, cancellationToken).ConfigureAwait(false);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData?.Context is { } context)
        {
            _changed.Remove(context);
        }

        base.SaveChangesFailed(eventData!);
    }

    private HashSet<UserId>? Take(DbContext context)
    {
        if (!_changed.TryGetValue(context, out var users))
        {
            return null;
        }

        _changed.Remove(context);
        foreach (var user in users)
        {
            lookup.Evict(user);
        }

        return users;
    }

    private void Collect(DbContext? context)
    {
        if (context is not IdentityDbContext)
        {
            return;
        }

        var users = new HashSet<UserId>();
        foreach (var entry in context.ChangeTracker.Entries<Membership>().Where(entry => entry.State is EntityState.Added or EntityState.Deleted or EntityState.Modified))
        {
            users.Add(entry.Entity.UserId);
        }

        foreach (var entry in context.ChangeTracker.Entries<Workspace>().Where(entry => entry.Entity.IsPersonal && entry.State is EntityState.Added or EntityState.Modified))
        {
            users.Add(entry.Entity.OwnerUserId);
        }

        // A workspace's second-factor requirement concerns all its members; a user's second factors concern the user (FR-ID-005).
        foreach (var entry in context.ChangeTracker.Entries<Workspace>().Where(entry => entry.State == EntityState.Modified && entry.Property(workspace => workspace.Settings).IsModified))
        {
            users.UnionWith(entry.Entity.Members.Select(member => member.UserId));
        }

        foreach (var entry in context.ChangeTracker.Entries<User>().Where(entry => entry.State == EntityState.Modified && entry.Property(user => user.Mfa).IsModified))
        {
            users.Add(entry.Entity.Id);
        }

        foreach (var entry in context.ChangeTracker.Entries<UserPasskey>().Where(entry => entry.State is EntityState.Added or EntityState.Deleted))
        {
            users.Add(entry.Entity.UserId);
        }

        if (users.Count > 0)
        {
            _changed.AddOrUpdate(context, users);
        }
    }
}

/// <summary>The notification channel of membership changes: its payload is the ids of the users concerned.</summary>
internal static class MembershipChannel
{
    public const string Name = "prismrag_membership";

    // A notification's payload must stay under 8000 bytes; 100 ids of 36 characters with commas do.
    private const int UsersPerNotification = 100;

    public static IEnumerable<string> Payloads(IEnumerable<UserId> users) =>
        users.Chunk(UsersPerNotification).Select(chunk => string.Join(',', chunk.Select(user => user.ToString())));

    public static object[] Parameters(string payload) => [new NpgsqlParameter("channel", Name), new NpgsqlParameter("payload", payload)];

    public static IEnumerable<UserId> Users(string payload) =>
        payload.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(text => UserId.TryParse(text, out var user) ? (UserId?)user : null).OfType<UserId>();
}

/// <summary>
/// Listens on <see cref="MembershipChannel.Name"/> and evicts the users notified from this host's cache. Each
/// time it (re)connects it clears the whole cache, because changes may have been missed while it was away.
/// </summary>
internal sealed partial class MembershipChangeListener(IServiceProvider services, MembershipLookup lookup, TimeProvider timeProvider, ILogger<MembershipChangeListener> logger) : BackgroundService
{
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(5);

    /// <summary>Completed once the listener is listening, for tests.</summary>
    public Task Listening => _listening.Task;

    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<PersistenceOptions>() is not { } options)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(options.ConnectionString, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
            {
                LogLost(logger, exception);
                await Task.Delay(_retryDelay, timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ListenAsync(string connectionString, CancellationToken stoppingToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            connection.Notification += (_, notification) =>
            {
                foreach (var user in MembershipChannel.Users(notification.Payload))
                {
                    lookup.Evict(user);
                }
            };
            await connection.OpenAsync(stoppingToken).ConfigureAwait(false);
            var listen = new NpgsqlCommand($"LISTEN {MembershipChannel.Name}", connection);
            await using (listen.ConfigureAwait(false))
            {
                await listen.ExecuteNonQueryAsync(stoppingToken).ConfigureAwait(false);
            }

            // Whatever changed while nobody listened is not known: start again.
            lookup.Clear();
            _listening.TrySetResult();
            while (!stoppingToken.IsCancellationRequested)
            {
                await connection.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The membership change listener lost its connection; it reconnects, and the membership cache starts again")]
    private static partial void LogLost(ILogger logger, Exception exception);
}

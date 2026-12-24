using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// An entity that records when and by whom it was created and last changed. The properties are set by
/// <see cref="AuditingInterceptor"/> when the entity is saved; an entity declares them with private setters.
/// </summary>
public interface IAuditable
{
    /// <summary>When the entity was first saved.</summary>
    DateTimeOffset CreatedAt { get; }

    /// <summary>Who first saved it: a user or a service principal.</summary>
    string CreatedBy { get; }

    /// <summary>When it was last saved.</summary>
    DateTimeOffset UpdatedAt { get; }

    /// <summary>Who last saved it.</summary>
    string UpdatedBy { get; }
}

/// <summary>Who is acting: the user or service principal on whose behalf changes are saved.</summary>
public interface ICurrentActor
{
    /// <summary>The actor's identifier as stored in the audit columns, such as <c>user:…</c> or <c>system</c>.</summary>
    string Id { get; }
}

/// <summary>The actor when no person or key is: the platform itself, for work it starts on its own.</summary>
public sealed class SystemActor : ICurrentActor
{
    /// <summary>The identifier of the platform as an actor.</summary>
    public const string Identifier = "system";

    /// <inheritdoc />
    public string Id => Identifier;
}

/// <summary>
/// Sets the audit properties of every <see cref="IAuditable"/> entity that is about to be saved: both pairs
/// on insert, the updated pair on update. The created pair of an updated entity is never written, whatever
/// the entity holds.
/// </summary>
/// <param name="timeProvider">Where the time comes from.</param>
/// <param name="actor">Who is acting.</param>
public sealed class AuditingInterceptor(TimeProvider timeProvider, ICurrentActor actor) : SaveChangesInterceptor
{
    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData?.Context);
        return base.SavingChanges(eventData!, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Stamp(eventData?.Context);
        return base.SavingChangesAsync(eventData!, result, cancellationToken);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var now = timeProvider.GetUtcNow();
        var who = actor.Id;
        foreach (var entry in context.ChangeTracker.Entries<IAuditable>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    Set(entry, nameof(IAuditable.CreatedAt), now);
                    Set(entry, nameof(IAuditable.CreatedBy), who);
                    Set(entry, nameof(IAuditable.UpdatedAt), now);
                    Set(entry, nameof(IAuditable.UpdatedBy), who);
                    break;
                case EntityState.Modified:
                    Set(entry, nameof(IAuditable.UpdatedAt), now);
                    Set(entry, nameof(IAuditable.UpdatedBy), who);
                    entry.Property(nameof(IAuditable.CreatedAt)).IsModified = false;
                    entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
                    break;
                default:
                    break;
            }
        }
    }

    // Through the change tracker, which can write a property whose setter is private.
    private static void Set(EntityEntry<IAuditable> entry, string property, object value) => entry.Property(property).CurrentValue = value;
}

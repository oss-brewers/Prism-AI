using Microsoft.EntityFrameworkCore;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>Saves what a piece of work changed, as one transaction.</summary>
public interface IUnitOfWork
{
    /// <summary>Whether anything is waiting to be saved.</summary>
    bool HasChanges { get; }

    /// <summary>
    /// Saves every tracked change. The domain events of the changed aggregates go to the outbox in the same save
    /// (the outbox interceptor). A change that lost a race with another is not saved and is reported as
    /// <see cref="ErrorKind.PreconditionFailed"/>.
    /// </summary>
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Forgets every change waiting to be saved, as a failed command must.</summary>
    void DiscardChanges();
}

/// <summary>The unit of work over one module's context.</summary>
/// <typeparam name="TContext">The context.</typeparam>
/// <param name="context">The context whose changes are saved.</param>
public sealed class UnitOfWork<TContext>(TContext context) : IUnitOfWork
    where TContext : DbContext
{
    /// <inheritdoc />
    public bool HasChanges => context.ChangeTracker.HasChanges();

    /// <inheritdoc />
    public async Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            return PersistenceErrors.From(exception);
        }
    }

    /// <inheritdoc />
    public void DiscardChanges() => context.ChangeTracker.Clear();
}

/// <summary>The errors persistence reports as results rather than exceptions.</summary>
public static class PersistenceErrors
{
    /// <summary>The code of a save that lost a race: the row changed since it was read.</summary>
    public const string StaleCode = "persistence.stale";

    /// <summary>
    /// The error for a save that changed a row someone else changed since it was read. The API turns it into
    /// 412 Precondition Failed, the answer to an entity tag that no longer matches.
    /// </summary>
    public static Error From(DbUpdateConcurrencyException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var what = exception.Entries.Count == 0
            ? "The record"
            : string.Join(", ", exception.Entries.Select(entry => entry.Metadata.DisplayName()).Distinct(StringComparer.Ordinal));
        return Error.PreconditionFailed(StaleCode, $"{what} changed after it was read. Read it again and repeat the change.");
    }
}

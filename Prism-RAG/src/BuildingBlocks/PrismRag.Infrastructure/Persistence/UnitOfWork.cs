using Microsoft.EntityFrameworkCore;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>Saves what a piece of work changed, as one transaction.</summary>
public interface IUnitOfWork
{
    /// <summary>
    /// Saves every tracked change. Before the save, the domain events of the changed aggregates are taken and
    /// handed to the registered <see cref="IDomainEventSink"/>s, which may add to the same save. A change that
    /// lost a race with another is not saved and is reported as <see cref="ErrorKind.PreconditionFailed"/>.
    /// </summary>
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Receives the domain events of a save before it happens, in the same context, so that whatever it records
/// (an outbox message, for one) is saved in the same transaction as the change that caused it.
/// </summary>
public interface IDomainEventSink
{
    /// <summary>Takes the events of one save.</summary>
    /// <param name="context">The context about to be saved.</param>
    /// <param name="events">The events, in the order the aggregates recorded them.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    ValueTask CollectAsync(DbContext context, IReadOnlyList<IDomainEvent> events, CancellationToken cancellationToken);
}

/// <summary>The unit of work over one module's context.</summary>
/// <typeparam name="TContext">The context.</typeparam>
/// <param name="context">The context whose changes are saved.</param>
/// <param name="sinks">Who receives the domain events. With none, the events stay with their aggregates.</param>
public sealed class UnitOfWork<TContext>(TContext context, IEnumerable<IDomainEventSink> sinks) : IUnitOfWork
    where TContext : DbContext
{
    private readonly IDomainEventSink[] _sinks = [.. sinks];

    /// <inheritdoc />
    public async Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        if (_sinks.Length > 0)
        {
            var events = context.ChangeTracker.Entries<IHasDomainEvents>()
                .SelectMany(entry => entry.Entity.TakeDomainEvents())
                .ToList();
            if (events.Count > 0)
            {
                foreach (var sink in _sinks)
                {
                    await sink.CollectAsync(context, events, cancellationToken).ConfigureAwait(false);
                }
            }
        }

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

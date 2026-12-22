namespace PrismRag.SharedKernel.Domain;

/// <summary>
/// The entity through which a cluster of related objects is changed and saved as one. It collects the
/// domain events its changes produce until the unit of work takes them for dispatch.
/// </summary>
/// <typeparam name="TId">The type of the id.</typeparam>
public abstract class AggregateRoot<TId> : Entity<TId>, IHasDomainEvents
    where TId : notnull
{
    private readonly List<IDomainEvent> _domainEvents = [];

    /// <summary>Creates an aggregate root with the given id.</summary>
    protected AggregateRoot(TId id)
        : base(id)
    {
    }

    /// <summary>The events recorded since the last dispatch, in the order they happened.</summary>
    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    /// <summary>Hands over the recorded events and forgets them, so that each event is dispatched once.</summary>
    public IReadOnlyList<IDomainEvent> TakeDomainEvents()
    {
        IDomainEvent[] events = [.. _domainEvents];
        _domainEvents.Clear();
        return events;
    }

    /// <summary>Records an event produced by a change to this aggregate.</summary>
    protected void AddDomainEvent(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}

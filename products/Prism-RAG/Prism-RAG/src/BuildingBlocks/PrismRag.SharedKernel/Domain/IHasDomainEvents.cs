namespace PrismRag.SharedKernel.Domain;

/// <summary>
/// Something that records domain events until they are taken for dispatch. Every aggregate root is one; the
/// unit of work finds the events of whatever it is about to save through this interface, whatever the type
/// of the aggregate's id.
/// </summary>
public interface IHasDomainEvents
{
    /// <summary>The events recorded since the last dispatch, in the order they happened.</summary>
    IReadOnlyList<IDomainEvent> DomainEvents { get; }

    /// <summary>Hands over the recorded events and forgets them, so that each event is dispatched once.</summary>
    IReadOnlyList<IDomainEvent> TakeDomainEvents();
}

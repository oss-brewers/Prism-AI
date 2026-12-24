namespace PrismRag.SharedKernel.Domain;

/// <summary>
/// Something that happened in the domain and that other parts of the system may react to. An aggregate
/// records its events while it changes; they are dispatched when the change is saved.
/// </summary>
public interface IDomainEvent
{
    /// <summary>When it happened.</summary>
    DateTimeOffset OccurredAt { get; }
}

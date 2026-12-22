namespace PrismRag.SharedKernel.Domain;

/// <summary>
/// An object with an identity. Two entities are equal when they have the same type and the same id,
/// whatever their other values are.
/// </summary>
/// <typeparam name="TId">The type of the id.</typeparam>
public abstract class Entity<TId> : IEquatable<Entity<TId>>
    where TId : notnull
{
    /// <summary>Creates an entity with the given id.</summary>
    protected Entity(TId id) => Id = id;

    /// <summary>The identity of the entity. It never changes.</summary>
    public TId Id { get; }

    /// <summary>Compares two entities by type and id.</summary>
    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) => left?.Equals(right) ?? right is null;

    /// <summary>Compares two entities by type and id.</summary>
    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) => !(left == right);

    /// <inheritdoc />
    public bool Equals(Entity<TId>? other) =>
        other is not null
        && (ReferenceEquals(this, other)
            || (GetType() == other.GetType() && EqualityComparer<TId>.Default.Equals(Id, other.Id)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as Entity<TId>);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(GetType(), Id);
}

namespace Prism.Agents.Conformance.Stores;

/// <summary>What an adapter supplies to run <c>TCK-STORE</c> (design 03, sections 6 and 8): one factory method that makes its stores over its
/// real dependency. A fixture that cannot start its dependency fails; it does not skip.</summary>
public interface IStoreFixture
{
    /// <summary>Makes a set of the adapter's stores. Each case uses tenants of its own, so a set may share its dependency with other cases.</summary>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The stores.</returns>
    ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct);
}

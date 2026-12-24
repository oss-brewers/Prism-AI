using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Storage.InMemory;

namespace Prism.Agents.Conformance.Tests;

/// <summary>The fixture of the in-memory stores: the one factory method an adapter writes to run TCK-STORE (design 03, section 8).</summary>
public sealed class InMemoryStoreFixture : IStoreFixture
{
    public ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct)
    {
        var stores = new InMemoryStores(new FakeTimeProvider());
        return ValueTask.FromResult(new StoreSet(stores.Runs, stores.Journal, stores.Sessions, stores.Tenants, stores.Audit, stores.Files) { ContextItems = stores.ContextItems, Data = stores.Data });
    }
}

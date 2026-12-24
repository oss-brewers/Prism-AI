using Prism.Agents.Conformance.Isolation;

namespace Prism.Agents.Conformance.Tests;

// WP-3.5: the store half of TCK-TENANCY, the cross-tenant probe, on the in-memory stores, which pass the same isolation suite as the durable ones
// (design 02, section 11).

[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public sealed class InMemoryStoreTenancyConformance(InMemoryStoreFixture fixture) : StoreTenancyConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

using Prism.Agents.Conformance.Stores;

namespace Prism.Agents.Conformance.Tests;

// WP-1.3: TCK-STORE on the in-memory stores, as an adapter's test project derives it (design 03, sections 6 and 8).

[Trait("Category", "Conformance")]
public sealed class InMemoryRunStoreConformance(InMemoryStoreFixture fixture) : RunStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class InMemoryStepJournalConformance(InMemoryStoreFixture fixture) : StepJournalConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class InMemorySessionStoreConformance(InMemoryStoreFixture fixture) : SessionStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class InMemoryTenantStoreConformance(InMemoryStoreFixture fixture) : TenantStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class InMemoryAuditStoreConformance(InMemoryStoreFixture fixture) : AuditStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class InMemoryFileStoreConformance(InMemoryStoreFixture fixture) : FileStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

// WP-5.3: the context items.
[Trait("Category", "Conformance")]
public sealed class InMemoryContextItemStoreConformance(InMemoryStoreFixture fixture) : ContextItemStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

// WP-3.10: a tenant's data.
[Trait("Category", "Conformance")]
public sealed class InMemoryTenantDataStoreConformance(InMemoryStoreFixture fixture) : TenantDataStoreConformanceTests<InMemoryStoreFixture>(fixture), IClassFixture<InMemoryStoreFixture>;

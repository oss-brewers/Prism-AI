using Prism.Agents.Conformance.Isolation;
using Prism.Agents.Conformance.Stores;

namespace Prism.Agents.IntegrationTests;

// WP-3.2: TCK-STORE on the PostgreSQL stores, as an adapter's test project derives it (design 03, sections 6 and 8). WP-3.5: the store half of
// TCK-TENANCY, the cross-tenant probe, on the same stores.

[Trait("Category", "Conformance")]
public sealed class PostgreSqlRunStoreConformance(PostgresFixture db) : RunStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlStepJournalConformance(PostgresFixture db) : StepJournalConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlSessionStoreConformance(PostgresFixture db) : SessionStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlTenantStoreConformance(PostgresFixture db) : TenantStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlAuditStoreConformance(PostgresFixture db) : AuditStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlFileStoreConformance(PostgresFixture db) : FileStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
public sealed class PostgreSqlContextItemStoreConformance(PostgresFixture db) : ContextItemStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

// WP-3.10: a tenant's data, and its erasure by prism_agents.erase_tenant.
[Trait("Category", "Conformance")]
public sealed class PostgreSqlTenantDataStoreConformance(PostgresFixture db) : TenantDataStoreConformanceTests<PostgreSqlStoreFixture>(db.Stores);

[Trait("Category", "Conformance")]
[Trait("Category", "Security")]
public sealed class PostgreSqlStoreTenancyConformance(PostgresFixture db) : StoreTenancyConformanceTests<PostgreSqlStoreFixture>(db.Stores);

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Tests.Persistence;

[Trait("Category", "Unit")]
public sealed class PostgresDialectTests
{
    private readonly PostgresDialect _dialect = PostgresDialect.Instance;

    [Fact]
    public void Fragments__parameters__are_named_and_never_inlined()
    {
        _dialect.ForUpdateSkipLocked.Should().Be("FOR UPDATE SKIP LOCKED");
        _dialect.Notify("channel", "@payload").Should().Be("SELECT pg_notify(@channel, @payload)");
        _dialect.AdvisoryTransactionLock("key").Should().Be("SELECT pg_advisory_xact_lock(@key)");
        _dialect.SetWorkspace("workspace").Should().Be("SELECT set_config('prism.tenant_id', @workspace, true)");
    }

    [Fact]
    public void Fragments__parameter_that_is_not_an_identifier__is_refused()
    {
        var act = () => _dialect.Notify("channel); DROP TABLE x; --", "payload");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void EnableWorkspaceRowLevelSecurity__table__enables_it_with_the_workspace_policy()
    {
        var statements = _dialect.EnableWorkspaceRowLevelSecurity("datasets");

        statements.Should().HaveCount(3);
        statements[0].Should().Be("ALTER TABLE \"datasets\" ENABLE ROW LEVEL SECURITY");
        statements[1].Should().Be("DROP POLICY IF EXISTS workspace_isolation ON \"datasets\"");
        statements[2].Should().Contain("CREATE POLICY workspace_isolation ON \"datasets\"")
            .And.Contain("USING ((workspace_id = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = 'system'))")
            .And.Contain("WITH CHECK ((workspace_id = NULLIF(current_setting('prismrag.workspace_id', true), '')::uuid OR current_setting('prismrag.scope', true) = 'system'))");
    }

    [Fact]
    public void SessionScope__role__takes_it_then_sets_workspace_and_scope_for_the_session()
    {
        _dialect.SessionScope("prism_rag_app", "workspace", "scope").Should().Be(
            "SET ROLE prism_rag_app; SELECT set_config('prism.tenant_id', @workspace, false), set_config('prism.system_scope', @scope, false)");
        _dialect.SessionScope(null, "workspace", "scope").Should().StartWith("SELECT set_config(");
        var act = () => _dialect.SessionScope("app; DROP ROLE x", "workspace", "scope");
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MoveEveryTableToTenant__moves_workspace_and_uuid_tenant_columns__and_creates_the_tenant_policy_where_security_was_on()
    {
        var statement = PostgresDialect.MoveEveryTableToTenant();

        statement.Should().StartWith("DO $tenant$")
            .And.Contain("a.attname = 'workspace_id' OR (a.attname = 'tenant_id' AND a.atttypid = 'uuid'::regtype)")
            .And.Contain("TYPE character varying(64) USING %I::text")
            .And.Contain("RENAME COLUMN %I TO tenant_id")
            .And.Contain("FORCE ROW LEVEL SECURITY")
            .And.Contain("CREATE POLICY tenant_isolation ON %I USING (tenant_id = NULLIF(current_setting(''prism.tenant_id'', true), '''') OR current_setting(''prism.system_scope'', true) = ''system'')")
            .And.Contain("pg_partitioned_table", "a table partitioned by its tenant is left to its owner");
    }

    [Fact]
    public void CreateMonthlyPartitions__months__loops_from_the_current_month()
    {
        var sql = _dialect.CreateMonthlyPartitions("audit_events", 3);

        sql.Should().Contain("FOR i IN 0..2 LOOP").And.Contain("'audit_events_' || to_char(month_start, 'YYYY_MM')").And.Contain("date_trunc('month', now())");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(121)]
    public void CreateMonthlyPartitions__months_out_of_range__is_refused(int months)
    {
        var act = () => _dialect.CreateMonthlyPartitions("audit_events", months);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Statements__table_that_is_not_an_identifier__is_refused()
    {
        var rls = () => _dialect.EnableWorkspaceRowLevelSecurity("Datasets");
        var partitions = () => _dialect.CreateMonthlyPartitions("x'; --", 1);

        rls.Should().Throw<ArgumentException>();
        partitions.Should().Throw<ArgumentException>();
    }
}

[Trait("Category", "Unit")]
public sealed class SchemaVersionTests
{
    [Theory]
    [InlineData("1.0", 1, 0)]
    [InlineData("12.34", 12, 34)]
    public void Parse__major_minor__is_read(string text, int major, int minor)
    {
        var version = SchemaVersion.Parse(text);

        version.Should().Be(new SchemaVersion(major, minor));
        version.ToString().Should().Be(text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.0.0")]
    [InlineData("1.x")]
    [InlineData("-1.0")]
    [InlineData(" 1.0")]
    public void TryParse__anything_else__fails(string? text)
    {
        SchemaVersion.TryParse(text, out _).Should().BeFalse();
        var act = () => SchemaVersion.Parse(text!);
        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Compare__versions__order_by_major_then_minor()
    {
        var a = new SchemaVersion(1, 9);
        var b = new SchemaVersion(2, 0);

        (a < b).Should().BeTrue();
        (b > a).Should().BeTrue();
        (a <= new SchemaVersion(1, 9)).Should().BeTrue();
        (b >= a).Should().BeTrue();
        new SchemaVersion(1, 2).CompareTo(new SchemaVersion(1, 10)).Should().BeNegative();
    }

    [Theory]
    [InlineData("1.0", "1.0", true)]
    [InlineData("1.0", "1.3", true)]
    [InlineData("1.3", "1.2", false)]
    [InlineData("1.0", "2.0", false)]
    [InlineData("2.0", "1.9", false)]
    public void CanRunAgainst__database__only_the_same_major_at_or_after_the_host(string host, string database, bool expected) =>
        SchemaVersion.Parse(host).CanRunAgainst(SchemaVersion.Parse(database)).Should().Be(expected);

    [Fact]
    public void Current__relational_schema__is_the_version_with_the_end_user_index_on_memories() => RelationalSchema.Current.Should().Be(new SchemaVersion(3, 1));
}

[Trait("Category", "Unit")]
public sealed class PersistenceRegistrationTests
{
    [Fact]
    public void AddPrismRagPersistence__without_a_connection_string__registers_nothing()
    {
        var services = new ServiceCollection();

        var added = services.AddPrismRagPersistence(new ConfigurationBuilder().Build());

        added.Should().BeFalse();
        services.Should().BeEmpty();
    }

    [Fact]
    public void AddPrismRagPersistence__with_a_connection_string__registers_the_context_and_the_guard()
    {
        var services = new ServiceCollection().AddLogging();

        var added = services.AddPrismRagPersistence(Configuration("Host=localhost;Database=x"));
        using var provider = services.BuildServiceProvider();

        added.Should().BeTrue();
        provider.GetRequiredService<PersistenceOptions>().ConnectionString.Should().Be("Host=localhost;Database=x;Timeout=5", "a host waits seconds for a connection that is not answered (D-R1-03)");
        provider.GetRequiredService<IRelationalDialect>().Should().BeSameAs(PostgresDialect.Instance);
        provider.GetRequiredService<ICurrentActor>().Id.Should().Be(SystemActor.Identifier);
        provider.GetServices<IHostedService>().Should().ContainSingle(service => service is SchemaVersionGuard);
        provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Should().ContainSingle(check => check.Name == RelationalStoreHealthCheck.Name, "readiness reflects the database");
        using var scope = provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<InfrastructureDbContext>().Should().NotBeNull();
        scope.ServiceProvider.GetRequiredService<UnitOfWork<InfrastructureDbContext>>().Should().NotBeNull();
    }

    [Fact]
    public void AddPrismRagPersistence__for_the_migrator__registers_no_guard()
    {
        var services = new ServiceCollection().AddLogging();

        services.AddPrismRagPersistence(Configuration("Host=localhost;Database=x"), checkSchemaVersion: false);
        using var provider = services.BuildServiceProvider();

        provider.GetServices<IHostedService>().Should().BeEmpty();
    }

    private static IConfiguration Configuration(string connectionString) =>
        new ConfigurationBuilder().AddInMemoryCollection([new($"ConnectionStrings:{PersistenceOptions.ConnectionStringName}", connectionString)]).Build();
}

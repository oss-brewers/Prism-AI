using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Tests.Persistence;

/// <summary>The dialect of MySQL, the relational tier 2 (WP-10.3), and the setting that chooses it.</summary>
[Trait("Category", "Unit")]
public sealed class MySqlDialectTests
{
    private readonly MySqlDialect _dialect = MySqlDialect.Instance;

    [Fact]
    public void Fragments__parameters__are_named_and_never_inlined()
    {
        _dialect.ForUpdateSkipLocked.Should().Be("FOR UPDATE SKIP LOCKED");
        _dialect.Notify("channel", "@payload").Should().Be("DO 0", "MySQL has no notifications: listeners poll");
        _dialect.AdvisoryTransactionLock("key").Should().Be("INSERT INTO `transaction_locks` (lock_key) VALUES (@key) ON DUPLICATE KEY UPDATE lock_key = lock_key");
        _dialect.SetWorkspace("workspace").Should().Be("SET @prismrag_workspace_id = @workspace");
        _dialect.CreateMonthlyPartitions("audit_events", 3).Should().Be("DO 0");
    }

    [Fact]
    public void Fragments__parameter_or_table_that_is_not_an_identifier__is_refused()
    {
        var notify = () => _dialect.Notify("channel); DROP TABLE x; --", "payload");
        var guard = () => _dialect.EnableWorkspaceRowLevelSecurity("x`; DROP TABLE y");
        var role = () => _dialect.SessionScope("app`; DROP ROLE x", "workspace", "scope");

        notify.Should().Throw<ArgumentException>();
        guard.Should().Throw<ArgumentException>();
        role.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SessionScope__role__takes_it_then_sets_workspace_and_scope_as_user_variables()
    {
        _dialect.SessionScope("prismrag_app", "workspace", "scope").Should().Be(
            "SET ROLE `prismrag_app`; SET @prismrag_workspace_id = @workspace, @prismrag_scope = @scope");
        _dialect.SessionScope(null, "workspace", "scope").Should().Be("SET @prismrag_workspace_id = @workspace, @prismrag_scope = @scope");
    }

    [Fact]
    public void EnableWorkspaceRowLevelSecurity__table__creates_a_guard_for_each_kind_of_write()
    {
        var statements = _dialect.EnableWorkspaceRowLevelSecurity("datasets");

        statements.Should().HaveCount(6);
        statements.Where((_, index) => index % 2 == 0).Should().Equal(
            "DROP TRIGGER IF EXISTS `workspace_guard_insert_datasets`",
            "DROP TRIGGER IF EXISTS `workspace_guard_update_datasets`",
            "DROP TRIGGER IF EXISTS `workspace_guard_delete_datasets`");
        statements[1].Should().StartWith("CREATE TRIGGER `workspace_guard_insert_datasets` BEFORE INSERT ON `datasets` FOR EACH ROW")
            .And.Contain("IF NOT ((COALESCE(NEW.workspace_id = NULLIF(@prismrag_workspace_id, ''), FALSE) OR COALESCE(@prismrag_scope = 'system', FALSE))) THEN")
            .And.Contain("SIGNAL SQLSTATE '45000'");
        statements[3].Should().Contain("BEFORE UPDATE").And.Contain("OLD.workspace_id").And.Contain("NEW.workspace_id");
        statements[5].Should().Contain("BEFORE DELETE").And.Contain("OLD.workspace_id").And.NotContain("NEW.");
    }

    [Fact]
    public void TriggerName__long_table__is_shortened_with_a_hash_within_64_characters()
    {
        var table = new string('t', 60);

        var name = MySqlDialect.TriggerName(table, "update");

        name.Should().HaveLength(64).And.StartWith("workspace_guard_update_");
        MySqlDialect.TriggerName(table, "update").Should().Be(name);
        MySqlDialect.TriggerName(table[..59] + "u", "update").Should().NotBe(name);
        MySqlDialect.TriggerName("files", "delete").Should().Be("workspace_guard_delete_files");
    }

    [Theory]
    [InlineData(null, RelationalProvider.Postgres)]
    [InlineData("", RelationalProvider.Postgres)]
    [InlineData("Postgres", RelationalProvider.Postgres)]
    [InlineData("postgresql", RelationalProvider.Postgres)]
    [InlineData("MySql", RelationalProvider.MySql)]
    [InlineData(" MYSQL ", RelationalProvider.MySql)]
    public void Provider__setting__names_a_provider(string? setting, RelationalProvider expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new(PersistenceOptions.ProviderSetting, setting)]).Build();

        PersistenceServiceCollectionExtensions.ProviderOf(configuration).Should().Be(expected);
        RelationalDialects.For(expected).Should().BeSameAs(expected == RelationalProvider.MySql ? MySqlDialect.Instance : PostgresDialect.Instance);
    }

    [Fact]
    public void Provider__unknown_name__is_refused_with_the_setting_named()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new(PersistenceOptions.ProviderSetting, "SqlServer")]).Build();

        var act = () => PersistenceServiceCollectionExtensions.ProviderOf(configuration);

        act.Should().Throw<InvalidOperationException>().WithMessage("PrismRag:Database:Provider: 'SqlServer' is not a relational provider*");
    }

    [Fact]
    public void Hosts__mysql__refuse_to_start_and_the_migrator_registers_its_dialect()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
        [
            new($"ConnectionStrings:{PersistenceOptions.ConnectionStringName}", "Server=localhost;Database=x"),
            new(PersistenceOptions.ProviderSetting, "MySql"),
        ]).Build();

        var host = () => new ServiceCollection().AddLogging().AddPrismRagPersistence(configuration);
        var migrator = new ServiceCollection().AddLogging();
        migrator.AddPrismRagPersistence(configuration, checkSchemaVersion: false);
        using var provider = migrator.BuildServiceProvider();

        host.Should().Throw<InvalidOperationException>().WithMessage("*the API host and the worker run against PostgreSQL only*");
        provider.GetRequiredService<IRelationalDialect>().Should().BeSameAs(MySqlDialect.Instance);
        provider.GetRequiredService<PersistenceOptions>().Provider.Should().Be(RelationalProvider.MySql);
    }
}

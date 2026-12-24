using PrismRag.Testing.Infrastructure;

namespace PrismRag.Migrator.Tests;

/// <summary>The step that seeds the agent templates the build ships (FR-AGT-002).</summary>
[Trait("Category", "Integration")]
[Collection(MigratorDatabaseCollection.Name)]
public sealed class AgentTemplatesSeedTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => Databases.Cancellation;

    [Fact]
    public async Task The_templates_are_seeded__a_changed_one_is_refreshed__and_again_changes_nothing()
    {
        var database = await server.CreateDatabaseAsync(cancellationToken: Cancellation);
        var seed = new AgentTemplatesSeed(database);

        var report = await Databases.Runner(database, seed).RunAsync(new MigrationRunOptions(), Cancellation);
        var seeded = await Databases.ScalarAsync(database, "SELECT count(*) FROM agent_templates");
        await Databases.ExecuteAsync(database, "UPDATE agent_templates SET title = 'Changed by hand' WHERE slug = 'knowledge-qa'");
        await Databases.Runner(database, seed).RunAsync(new MigrationRunOptions(), Cancellation);

        report.Seeds.Should().Contain(seed.Name);
        int.Parse(seeded!, System.Globalization.CultureInfo.InvariantCulture).Should().BePositive();
        (await Databases.ScalarAsync(database, "SELECT count(*) FROM agent_templates")).Should().Be(seeded);
        (await Databases.ScalarAsync(database, "SELECT title FROM agent_templates WHERE slug = 'knowledge-qa' AND locale = 'en'")).Should().Be("Knowledge Q&A");
        (await Databases.ScalarAsync(database, "SELECT kind FROM agent_templates WHERE slug = 'knowledge-qa'")).Should().Be("conversational");
    }
}

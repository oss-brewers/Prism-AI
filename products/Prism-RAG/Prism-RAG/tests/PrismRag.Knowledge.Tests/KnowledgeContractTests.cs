using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Knowledge.Tests;

/// <summary>The module's database model against its migrations: every table, column, length and index.</summary>
[Trait("Category", "Unit")]
public sealed class KnowledgeModelTests
{
    [Fact]
    public async Task The_model__matches_its_last_migration()
    {
        await using var context = ModuleContexts.Knowledge("Host=localhost;Database=never_opened");

        ModuleModel.HasPendingChanges(context).Should().BeFalse("a change of the model needs a migration");
    }
}

/// <summary>The module's routes, their names and their groups, against the committed API description.</summary>
[Trait("Category", "Component")]
public sealed class KnowledgeContractTests(PostgresFixture server) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_routes__are_in_the_api_description()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);

        var routes = ModuleRoutes.Mapped(host, typeof(KnowledgeModule).Assembly);

        routes.Should().HaveCount(60, "a route that goes, or comes, is a change of the API; the public document image went with embedding in C3.4, the dataset template pins came with C4.4, and the parsing-mode catalogue went with C7.1");
        ModuleRoutes.Described().Should().Contain(routes);
    }
}

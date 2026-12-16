using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Conversations.Tests;

/// <summary>The module's database model against its migrations: every table, column, length and index.</summary>
[Trait("Category", "Unit")]
public sealed class ConversationsModelTests
{
    [Fact]
    public async Task The_model__matches_its_last_migration()
    {
        await using var context = ModuleContexts.Conversations("Host=localhost;Database=never_opened");

        context.Database.HasPendingModelChanges().Should().BeFalse("a change of the model needs a migration");
    }
}

/// <summary>The module's routes, their names and their groups, against the committed API description.</summary>
[Trait("Category", "Component")]
public sealed class ConversationsContractTests(PostgresFixture server) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_routes__are_in_the_api_description()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);

        var routes = ModuleRoutes.Mapped(host, typeof(ConversationsModule).Assembly);

        routes.Should().HaveCount(46, "a route that goes, or comes, is a change of the API");
        ModuleRoutes.Described().Should().Contain(routes);
    }
}

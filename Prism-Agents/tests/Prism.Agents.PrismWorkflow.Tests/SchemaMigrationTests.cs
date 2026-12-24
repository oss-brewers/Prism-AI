using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.12 (design 02, section 8; STO-6): the host gives <c>prism-agents migrate</c> the migration of Prism AI Workflow's schema with
/// <c>MigrateSchemaWith</c>, which registers an <see cref="ISchemaMigration"/> for <c>prism_workflow</c> that runs the host's migrator with the
/// owner's connection; a host that gives none registers none.</summary>
[Trait("Category", "Unit")]
public sealed class SchemaMigrationTests
{
    [Fact]
    public async Task MigrateSchemaWith_registers_the_migration_of_prism_workflow_over_the_owners_connection()
    {
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddPrismAgents().UsePrismWorkflowHost(host => host.MigrateSchemaWith((owner, _) =>
        {
            calls.Add(owner);
            return Task.FromResult<IReadOnlyList<string>>(["0001_initial"]);
        }));
        await using var provider = services.BuildServiceProvider();

        var migration = provider.GetServices<ISchemaMigration>().Should().ContainSingle().Subject;
        migration.Component.Should().Be("prism_workflow");
        (await migration.MigrateAsync("Host=db;Username=owner", Runs.Ct)).Should().Equal(["0001_initial"]);
        calls.Should().Equal(["Host=db;Username=owner"]);
        await FluentActions.Awaiting(async () => await migration.MigrateAsync(" ", Runs.Ct)).Should().ThrowAsync<ArgumentException>();
        FluentActions.Invoking(() => services.AddPrismAgents().UsePrismWorkflowHost(host => host.MigrateSchemaWith(null!))).Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task A_host_that_gives_no_migration_registers_none()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().UsePrismWorkflowHost();
        await using var provider = services.BuildServiceProvider();

        provider.GetServices<ISchemaMigration>().Should().BeEmpty();
    }
}

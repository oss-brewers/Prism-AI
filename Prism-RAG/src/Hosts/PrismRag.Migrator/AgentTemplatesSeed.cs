using System.Data.Common;
using PrismRag.Infrastructure.Migrations.MySql;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator;

/// <summary>
/// The step "seed agent templates" (WP-6.3): the templates the build ships are added to <c>agent_templates</c>, and
/// those a previous release seeded are refreshed, so that the gallery is the release's.
/// </summary>
/// <param name="connectionString">The database the migrator migrates.</param>
/// <param name="provider">Its provider: the agents module's context is made on it.</param>
internal sealed class AgentTemplatesSeed(string connectionString, RelationalProvider provider = RelationalProvider.Postgres) : ISeed
{
    /// <inheritdoc />
    public string Name => "agent-templates";

    /// <inheritdoc />
    public int Order => 200;

    /// <inheritdoc />
    public Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken) => provider == RelationalProvider.MySql
        ? MySqlModuleContexts.SeedAgentTemplatesAsync(connectionString, cancellationToken)
        : ModuleContexts.SeedAgentTemplatesAsync(connectionString, cancellationToken);
}

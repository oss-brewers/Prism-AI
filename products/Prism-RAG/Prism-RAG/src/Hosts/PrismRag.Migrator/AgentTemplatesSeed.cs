using System.Data.Common;
using PrismRag.Infrastructure.Migrations.Postgres;

namespace PrismRag.Migrator;

/// <summary>
/// The step "seed agent templates" (WP-6.3): the templates the build ships are added to <c>agent_templates</c>, and
/// those a previous release seeded are refreshed, so that the gallery is the release's.
/// </summary>
/// <param name="connectionString">The database the migrator migrates.</param>
internal sealed class AgentTemplatesSeed(string connectionString) : ISeed
{
    /// <inheritdoc />
    public string Name => "agent-templates";

    /// <inheritdoc />
    public int Order => 200;

    /// <inheritdoc />
    public Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken) =>
        ModuleContexts.SeedAgentTemplatesAsync(connectionString, cancellationToken);
}

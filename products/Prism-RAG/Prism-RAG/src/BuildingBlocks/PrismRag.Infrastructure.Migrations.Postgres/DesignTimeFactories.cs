using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.Postgres;

/// <summary>
/// Builds the infrastructure context for the <c>dotnet ef</c> tool, which creates migrations without a
/// running host. Creating a migration does not connect, so the connection string only has to be well formed.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
public sealed class InfrastructureDesignTimeFactory : IDesignTimeDbContextFactory<InfrastructureDbContext>
{
    /// <summary>The connection string the tool is given. It is never opened.</summary>
    public const string DesignTimeConnectionString = "Host=localhost;Database=prismrag_design";

    /// <inheritdoc />
    public InfrastructureDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<InfrastructureDbContext>()
            .UsePrismRagPostgres<InfrastructureDbContext>(DesignTimeConnectionString, MigrationsAssembly.Name)
            .Options;
        return new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)options);
    }
}

/// <summary>Builds the identity module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class IdentityDesignTimeFactory : IDesignTimeDbContextFactory<Identity.Infrastructure.IdentityDbContext>
{
    /// <inheritdoc />
    public Identity.Infrastructure.IdentityDbContext CreateDbContext(string[] args) =>
        (Identity.Infrastructure.IdentityDbContext)ModuleContexts.Identity(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the platform module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class PlatformDesignTimeFactory : IDesignTimeDbContextFactory<Platform.Infrastructure.PlatformDbContext>
{
    /// <inheritdoc />
    public Platform.Infrastructure.PlatformDbContext CreateDbContext(string[] args) =>
        (Platform.Infrastructure.PlatformDbContext)ModuleContexts.Platform(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the models module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ModelsDesignTimeFactory : IDesignTimeDbContextFactory<PrismRag.Models.Infrastructure.ModelsDbContext>
{
    /// <inheritdoc />
    public PrismRag.Models.Infrastructure.ModelsDbContext CreateDbContext(string[] args) =>
        (PrismRag.Models.Infrastructure.ModelsDbContext)ModuleContexts.Models(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the knowledge module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class KnowledgeDesignTimeFactory : IDesignTimeDbContextFactory<Knowledge.Infrastructure.KnowledgeDbContext>
{
    /// <inheritdoc />
    public Knowledge.Infrastructure.KnowledgeDbContext CreateDbContext(string[] args) =>
        (Knowledge.Infrastructure.KnowledgeDbContext)ModuleContexts.Knowledge(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the ingestion module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class IngestionDesignTimeFactory : IDesignTimeDbContextFactory<Ingestion.Infrastructure.IngestionDbContext>
{
    /// <inheritdoc />
    public Ingestion.Infrastructure.IngestionDbContext CreateDbContext(string[] args) =>
        (Ingestion.Infrastructure.IngestionDbContext)ModuleContexts.Ingestion(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the conversations module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ConversationsDesignTimeFactory : IDesignTimeDbContextFactory<Conversations.Infrastructure.ConversationsDbContext>
{
    /// <inheritdoc />
    public Conversations.Infrastructure.ConversationsDbContext CreateDbContext(string[] args) =>
        (Conversations.Infrastructure.ConversationsDbContext)ModuleContexts.Conversations(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the agents module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class AgentsDesignTimeFactory : IDesignTimeDbContextFactory<Agents.Infrastructure.AgentsDbContext>
{
    /// <inheritdoc />
    public Agents.Infrastructure.AgentsDbContext CreateDbContext(string[] args) =>
        (Agents.Infrastructure.AgentsDbContext)ModuleContexts.Agents(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the compilation module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class CompilationDesignTimeFactory : IDesignTimeDbContextFactory<Compilation.Infrastructure.CompilationDbContext>
{
    /// <inheritdoc />
    public Compilation.Infrastructure.CompilationDbContext CreateDbContext(string[] args) =>
        (Compilation.Infrastructure.CompilationDbContext)ModuleContexts.Compilation(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the memory module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class MemoryDesignTimeFactory : IDesignTimeDbContextFactory<Memory.Infrastructure.MemoryDbContext>
{
    /// <inheritdoc />
    public Memory.Infrastructure.MemoryDbContext CreateDbContext(string[] args) =>
        (Memory.Infrastructure.MemoryDbContext)ModuleContexts.Memory(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the retrieval module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class RetrievalDesignTimeFactory : IDesignTimeDbContextFactory<Retrieval.Evaluation.RetrievalDbContext>
{
    /// <inheritdoc />
    public Retrieval.Evaluation.RetrievalDbContext CreateDbContext(string[] args) =>
        (Retrieval.Evaluation.RetrievalDbContext)ModuleContexts.Retrieval(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the channels module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ChannelsDesignTimeFactory : IDesignTimeDbContextFactory<Channels.Infrastructure.ChannelsDbContext>
{
    /// <inheritdoc />
    public Channels.Infrastructure.ChannelsDbContext CreateDbContext(string[] args) =>
        (Channels.Infrastructure.ChannelsDbContext)ModuleContexts.Channels(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the connectors module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ConnectorsDesignTimeFactory : IDesignTimeDbContextFactory<Connectors.Infrastructure.ConnectorsDbContext>
{
    /// <inheritdoc />
    public Connectors.Infrastructure.ConnectorsDbContext CreateDbContext(string[] args) =>
        (Connectors.Infrastructure.ConnectorsDbContext)ModuleContexts.Connectors(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the AI runtime's context for the <c>dotnet ef</c> tool.</summary>[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class AiRuntimeDesignTimeFactory : IDesignTimeDbContextFactory<AI.Runs.AiRuntimeDbContext>
{
    /// <inheritdoc />
    public AI.Runs.AiRuntimeDbContext CreateDbContext(string[] args) =>
        (AI.Runs.AiRuntimeDbContext)ModuleContexts.AiRuntime(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>
/// The contexts of the modules, for the migrator: a module's context is internal to the module, and this
/// assembly, which holds the module's migrations, is the one that may build it.
/// </summary>
public static class ModuleContexts
{
    /// <summary>The name the identity module's migrations are recorded under.</summary>
    public const string IdentityModule = "identity";

    /// <summary>
    /// The identity tables whose <c>workspace_id</c> decides who may enter a workspace: they are read before any
    /// workspace scope exists (a credential is found by its prefix or id), and across workspaces for a user's list,
    /// so they carry no row-level security. So do the roles a provisioned group gives in workspaces (WP-10.1): a group
    /// belongs to the platform, and its roles are read with the user's memberships.
    /// </summary>
    public static IReadOnlyList<string> IdentityRoutingTables { get; } = ["workspace_members", "invitations", "api_keys", "embed_tokens", "group_workspace_roles"];

    /// <summary>The name the platform module's migrations are recorded under.</summary>
    public const string PlatformModule = "platform";

    /// <summary>
    /// The platform's audit log: written by every workspace and read across them by platform administrators, and
    /// append-only; a record's <c>workspace_id</c> says where it happened and isolates nothing.
    /// </summary>
    public static IReadOnlyList<string> PlatformUnisolatedTables { get; } = ["audit_events"];

    /// <summary>The name the models module's migrations are recorded under.</summary>
    public const string ModelsModule = "models";

    /// <summary>The name the knowledge module's migrations are recorded under.</summary>
    public const string KnowledgeModule = "knowledge";

    /// <summary>The name the ingestion module's migrations are recorded under.</summary>
    public const string IngestionModule = "ingestion";

    /// <summary>The ingestion module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Ingestion(string connectionString) =>
        new Ingestion.Infrastructure.IngestionDbContext(
            (DbContextOptions<Ingestion.Infrastructure.IngestionDbContext>)new DbContextOptionsBuilder<Ingestion.Infrastructure.IngestionDbContext>()
                .UsePrismRagPostgres<Ingestion.Infrastructure.IngestionDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the conversations module's migrations are recorded under.</summary>
    public const string ConversationsModule = "conversations";

    /// <summary>The conversations module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Conversations(string connectionString) =>
        new Conversations.Infrastructure.ConversationsDbContext(
            (DbContextOptions<Conversations.Infrastructure.ConversationsDbContext>)new DbContextOptionsBuilder<Conversations.Infrastructure.ConversationsDbContext>()
                .UsePrismRagPostgres<Conversations.Infrastructure.ConversationsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the agents module's migrations are recorded under.</summary>
    public const string AgentsModule = "agents";

    /// <summary>The agents module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Agents(string connectionString) =>
        new Agents.Infrastructure.AgentsDbContext(
            (DbContextOptions<Agents.Infrastructure.AgentsDbContext>)new DbContextOptionsBuilder<Agents.Infrastructure.AgentsDbContext>()
                .UsePrismRagPostgres<Agents.Infrastructure.AgentsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>
    /// Seeds the agent templates the build ships (FR-AGT-002) into <c>agent_templates</c>: the missing ones added, the
    /// others refreshed. Applying it again changes nothing. Returns how many rows it wrote.
    /// </summary>
    public static async Task<int> SeedAgentTemplatesAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var context = (Agents.Infrastructure.AgentsDbContext)Agents(connectionString);
        return await global::PrismRag.Agents.Application.AgentTemplates.SeedAsync(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The name the compilation module's migrations are recorded under.</summary>
    public const string CompilationModule = "compilation";

    /// <summary>The compilation module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Compilation(string connectionString) =>
        new Compilation.Infrastructure.CompilationDbContext(
            (DbContextOptions<Compilation.Infrastructure.CompilationDbContext>)new DbContextOptionsBuilder<Compilation.Infrastructure.CompilationDbContext>()
                .UsePrismRagPostgres<Compilation.Infrastructure.CompilationDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the memory module's migrations are recorded under.</summary>
    public const string MemoryModule = "memory";

    /// <summary>The memory module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Memory(string connectionString) =>
        new Memory.Infrastructure.MemoryDbContext(
            (DbContextOptions<Memory.Infrastructure.MemoryDbContext>)new DbContextOptionsBuilder<Memory.Infrastructure.MemoryDbContext>()
                .UsePrismRagPostgres<Memory.Infrastructure.MemoryDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the retrieval module's migrations are recorded under.</summary>
    public const string RetrievalModule = "retrieval";

    /// <summary>The retrieval module's context on the database, with this assembly's migrations: evaluation sets, their runs and saved queries.</summary>
    public static DbContext Retrieval(string connectionString) =>
        new Retrieval.Evaluation.RetrievalDbContext(
            (DbContextOptions<Retrieval.Evaluation.RetrievalDbContext>)new DbContextOptionsBuilder<Retrieval.Evaluation.RetrievalDbContext>()
                .UsePrismRagPostgres<Retrieval.Evaluation.RetrievalDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the channels module's migrations are recorded under.</summary>
    public const string ChannelsModule = "channels";

    /// <summary>The channels module's context on the database, with this assembly's migrations: channels and their conversations.</summary>
    public static DbContext Channels(string connectionString) =>
        new Channels.Infrastructure.ChannelsDbContext(
            (DbContextOptions<Channels.Infrastructure.ChannelsDbContext>)new DbContextOptionsBuilder<Channels.Infrastructure.ChannelsDbContext>()
                .UsePrismRagPostgres<Channels.Infrastructure.ChannelsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the connectors module's migrations are recorded under.</summary>
    public const string ConnectorsModule = "connectors";

    /// <summary>The connectors module's context on the database, with this assembly's migrations: data sources, links, runs and items.</summary>
    public static DbContext Connectors(string connectionString) =>
        new Connectors.Infrastructure.ConnectorsDbContext(
            (DbContextOptions<Connectors.Infrastructure.ConnectorsDbContext>)new DbContextOptionsBuilder<Connectors.Infrastructure.ConnectorsDbContext>()
                .UsePrismRagPostgres<Connectors.Infrastructure.ConnectorsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the AI runtime's migrations are recorded under.</summary>
    public const string AiRuntimeModule = "ai";

    /// <summary>The AI runtime's context on the database, with this assembly's migrations: the run tables.</summary>
    public static DbContext AiRuntime(string connectionString) =>
        new AI.Runs.AiRuntimeDbContext(
            (DbContextOptions<AI.Runs.AiRuntimeDbContext>)new DbContextOptionsBuilder<AI.Runs.AiRuntimeDbContext>()
                .UsePrismRagPostgres<AI.Runs.AiRuntimeDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The knowledge module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Knowledge(string connectionString) =>
        new Knowledge.Infrastructure.KnowledgeDbContext(
            (DbContextOptions<Knowledge.Infrastructure.KnowledgeDbContext>)new DbContextOptionsBuilder<Knowledge.Infrastructure.KnowledgeDbContext>()
                .UsePrismRagPostgres<Knowledge.Infrastructure.KnowledgeDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The models module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Models(string connectionString) =>
        new PrismRag.Models.Infrastructure.ModelsDbContext(
            (DbContextOptions<PrismRag.Models.Infrastructure.ModelsDbContext>)new DbContextOptionsBuilder<PrismRag.Models.Infrastructure.ModelsDbContext>()
                .UsePrismRagPostgres<PrismRag.Models.Infrastructure.ModelsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The platform module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Platform(string connectionString) =>
        new Platform.Infrastructure.PlatformDbContext(
            (DbContextOptions<Platform.Infrastructure.PlatformDbContext>)new DbContextOptionsBuilder<Platform.Infrastructure.PlatformDbContext>()
                .UsePrismRagPostgres<Platform.Infrastructure.PlatformDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The identity module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Identity(string connectionString) =>
        new Identity.Infrastructure.IdentityDbContext(
            (DbContextOptions<Identity.Infrastructure.IdentityDbContext>)new DbContextOptionsBuilder<Identity.Infrastructure.IdentityDbContext>()
                .UsePrismRagPostgres<Identity.Infrastructure.IdentityDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);
}

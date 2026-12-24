using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.MySql;

/// <summary>
/// Builds the infrastructure context on MySQL for the <c>dotnet ef</c> tool, which creates migrations without a running
/// host. The server version is fixed (<see cref="MySqlRelational.ServerVersion"/>), so the connection string is never opened.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
public sealed class InfrastructureDesignTimeFactory : IDesignTimeDbContextFactory<InfrastructureDbContext>
{
    /// <summary>The connection string the tool is given. It is never opened.</summary>
    public const string DesignTimeConnectionString = "Server=localhost;Database=prismrag_design";

    /// <inheritdoc />
    public InfrastructureDbContext CreateDbContext(string[] args) => (InfrastructureDbContext)MySqlModuleContexts.Infrastructure(DesignTimeConnectionString);
}

/// <summary>Builds the Identity context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class IdentityDesignTimeFactory : IDesignTimeDbContextFactory<Identity.Infrastructure.IdentityDbContext>
{
    /// <inheritdoc />
    public Identity.Infrastructure.IdentityDbContext CreateDbContext(string[] args) =>
        (Identity.Infrastructure.IdentityDbContext)MySqlModuleContexts.Identity(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Platform context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class PlatformDesignTimeFactory : IDesignTimeDbContextFactory<Platform.Infrastructure.PlatformDbContext>
{
    /// <inheritdoc />
    public Platform.Infrastructure.PlatformDbContext CreateDbContext(string[] args) =>
        (Platform.Infrastructure.PlatformDbContext)MySqlModuleContexts.Platform(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Models context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ModelsDesignTimeFactory : IDesignTimeDbContextFactory<Models.Infrastructure.ModelsDbContext>
{
    /// <inheritdoc />
    public Models.Infrastructure.ModelsDbContext CreateDbContext(string[] args) =>
        (Models.Infrastructure.ModelsDbContext)MySqlModuleContexts.Models(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Knowledge context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class KnowledgeDesignTimeFactory : IDesignTimeDbContextFactory<Knowledge.Infrastructure.KnowledgeDbContext>
{
    /// <inheritdoc />
    public Knowledge.Infrastructure.KnowledgeDbContext CreateDbContext(string[] args) =>
        (Knowledge.Infrastructure.KnowledgeDbContext)MySqlModuleContexts.Knowledge(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the AiRuntime context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class AiRuntimeDesignTimeFactory : IDesignTimeDbContextFactory<AI.Runs.AiRuntimeDbContext>
{
    /// <inheritdoc />
    public AI.Runs.AiRuntimeDbContext CreateDbContext(string[] args) =>
        (AI.Runs.AiRuntimeDbContext)MySqlModuleContexts.AiRuntime(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Ingestion context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class IngestionDesignTimeFactory : IDesignTimeDbContextFactory<Ingestion.Infrastructure.IngestionDbContext>
{
    /// <inheritdoc />
    public Ingestion.Infrastructure.IngestionDbContext CreateDbContext(string[] args) =>
        (Ingestion.Infrastructure.IngestionDbContext)MySqlModuleContexts.Ingestion(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Conversations context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ConversationsDesignTimeFactory : IDesignTimeDbContextFactory<Conversations.Infrastructure.ConversationsDbContext>
{
    /// <inheritdoc />
    public Conversations.Infrastructure.ConversationsDbContext CreateDbContext(string[] args) =>
        (Conversations.Infrastructure.ConversationsDbContext)MySqlModuleContexts.Conversations(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Agents context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class AgentsDesignTimeFactory : IDesignTimeDbContextFactory<Agents.Infrastructure.AgentsDbContext>
{
    /// <inheritdoc />
    public Agents.Infrastructure.AgentsDbContext CreateDbContext(string[] args) =>
        (Agents.Infrastructure.AgentsDbContext)MySqlModuleContexts.Agents(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Compilation context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class CompilationDesignTimeFactory : IDesignTimeDbContextFactory<Compilation.Infrastructure.CompilationDbContext>
{
    /// <inheritdoc />
    public Compilation.Infrastructure.CompilationDbContext CreateDbContext(string[] args) =>
        (Compilation.Infrastructure.CompilationDbContext)MySqlModuleContexts.Compilation(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Memory context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class MemoryDesignTimeFactory : IDesignTimeDbContextFactory<Memory.Infrastructure.MemoryDbContext>
{
    /// <inheritdoc />
    public Memory.Infrastructure.MemoryDbContext CreateDbContext(string[] args) =>
        (Memory.Infrastructure.MemoryDbContext)MySqlModuleContexts.Memory(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Retrieval context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class RetrievalDesignTimeFactory : IDesignTimeDbContextFactory<Retrieval.Evaluation.RetrievalDbContext>
{
    /// <inheritdoc />
    public Retrieval.Evaluation.RetrievalDbContext CreateDbContext(string[] args) =>
        (Retrieval.Evaluation.RetrievalDbContext)MySqlModuleContexts.Retrieval(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Connectors context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ConnectorsDesignTimeFactory : IDesignTimeDbContextFactory<Connectors.Infrastructure.ConnectorsDbContext>
{
    /// <inheritdoc />
    public Connectors.Infrastructure.ConnectorsDbContext CreateDbContext(string[] args) =>
        (Connectors.Infrastructure.ConnectorsDbContext)MySqlModuleContexts.Connectors(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the Channels context on MySQL for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ChannelsDesignTimeFactory : IDesignTimeDbContextFactory<Channels.Infrastructure.ChannelsDbContext>
{
    /// <inheritdoc />
    public Channels.Infrastructure.ChannelsDbContext CreateDbContext(string[] args) =>
        (Channels.Infrastructure.ChannelsDbContext)MySqlModuleContexts.Channels(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>
/// The contexts of the modules on MySQL, with this assembly's migrations, for the migrator and the tests: a module's
/// context is internal to the module, and this assembly, which holds the module's MySQL migrations, may build it. The
/// modules' names are those of PostgreSQL's assembly; each module's history table is the same on both.
/// </summary>
public static class MySqlModuleContexts
{
    /// <summary>The infrastructure context: <c>schema_info</c>, the outbox and the inbox.</summary>
    public static DbContext Infrastructure(string connectionString, params IInterceptor[] interceptors) =>
        new InfrastructureDbContext(MySqlRelational.OptionsFor<InfrastructureDbContext>(connectionString, interceptors));

    /// <summary>The Identity context.</summary>
    public static DbContext Identity(string connectionString, params IInterceptor[] interceptors) =>
        new Identity.Infrastructure.IdentityDbContext(MySqlRelational.OptionsFor<Identity.Infrastructure.IdentityDbContext>(connectionString, interceptors));

    /// <summary>The Platform context.</summary>
    public static DbContext Platform(string connectionString, params IInterceptor[] interceptors) =>
        new Platform.Infrastructure.PlatformDbContext(MySqlRelational.OptionsFor<Platform.Infrastructure.PlatformDbContext>(connectionString, interceptors));

    /// <summary>The Models context.</summary>
    public static DbContext Models(string connectionString, params IInterceptor[] interceptors) =>
        new Models.Infrastructure.ModelsDbContext(MySqlRelational.OptionsFor<Models.Infrastructure.ModelsDbContext>(connectionString, interceptors));

    /// <summary>The Knowledge context.</summary>
    public static DbContext Knowledge(string connectionString, params IInterceptor[] interceptors) =>
        new Knowledge.Infrastructure.KnowledgeDbContext(MySqlRelational.OptionsFor<Knowledge.Infrastructure.KnowledgeDbContext>(connectionString, interceptors));

    /// <summary>The AiRuntime context.</summary>
    public static DbContext AiRuntime(string connectionString, params IInterceptor[] interceptors) =>
        new AI.Runs.AiRuntimeDbContext(MySqlRelational.OptionsFor<AI.Runs.AiRuntimeDbContext>(connectionString, interceptors));

    /// <summary>The Ingestion context.</summary>
    public static DbContext Ingestion(string connectionString, params IInterceptor[] interceptors) =>
        new Ingestion.Infrastructure.IngestionDbContext(MySqlRelational.OptionsFor<Ingestion.Infrastructure.IngestionDbContext>(connectionString, interceptors));

    /// <summary>The Conversations context.</summary>
    public static DbContext Conversations(string connectionString, params IInterceptor[] interceptors) =>
        new Conversations.Infrastructure.ConversationsDbContext(MySqlRelational.OptionsFor<Conversations.Infrastructure.ConversationsDbContext>(connectionString, interceptors));

    /// <summary>The Agents context.</summary>
    public static DbContext Agents(string connectionString, params IInterceptor[] interceptors) =>
        new Agents.Infrastructure.AgentsDbContext(MySqlRelational.OptionsFor<Agents.Infrastructure.AgentsDbContext>(connectionString, interceptors));

    /// <summary>The Compilation context.</summary>
    public static DbContext Compilation(string connectionString, params IInterceptor[] interceptors) =>
        new Compilation.Infrastructure.CompilationDbContext(MySqlRelational.OptionsFor<Compilation.Infrastructure.CompilationDbContext>(connectionString, interceptors));

    /// <summary>The Memory context.</summary>
    public static DbContext Memory(string connectionString, params IInterceptor[] interceptors) =>
        new Memory.Infrastructure.MemoryDbContext(MySqlRelational.OptionsFor<Memory.Infrastructure.MemoryDbContext>(connectionString, interceptors));

    /// <summary>The Retrieval context.</summary>
    public static DbContext Retrieval(string connectionString, params IInterceptor[] interceptors) =>
        new Retrieval.Evaluation.RetrievalDbContext(MySqlRelational.OptionsFor<Retrieval.Evaluation.RetrievalDbContext>(connectionString, interceptors));

    /// <summary>The Connectors context.</summary>
    public static DbContext Connectors(string connectionString, params IInterceptor[] interceptors) =>
        new Connectors.Infrastructure.ConnectorsDbContext(MySqlRelational.OptionsFor<Connectors.Infrastructure.ConnectorsDbContext>(connectionString, interceptors));

    /// <summary>The Channels context.</summary>
    public static DbContext Channels(string connectionString, params IInterceptor[] interceptors) =>
        new Channels.Infrastructure.ChannelsDbContext(MySqlRelational.OptionsFor<Channels.Infrastructure.ChannelsDbContext>(connectionString, interceptors));

    /// <summary>Every module's context on the database, with its module's name, in the order the migrator applies them.</summary>
    public static IReadOnlyList<(string Module, Func<string, DbContext> Create)> All { get; } =
    [
        (InfrastructureModule.Name, connection => Infrastructure(connection)),
        ("identity", connection => Identity(connection)),
        ("platform", connection => Platform(connection)),
        ("models", connection => Models(connection)),
        ("knowledge", connection => Knowledge(connection)),
        ("ai", connection => AiRuntime(connection)),
        ("ingestion", connection => Ingestion(connection)),
        ("conversations", connection => Conversations(connection)),
        ("agents", connection => Agents(connection)),
        ("compilation", connection => Compilation(connection)),
        ("memory", connection => Memory(connection)),
        ("retrieval", connection => Retrieval(connection)),
        ("connectors", connection => Connectors(connection)),
        ("channels", connection => Channels(connection)),
    ];

    /// <summary>
    /// Seeds the agent templates the build ships into <c>agent_templates</c>, as on PostgreSQL. Returns how many rows it wrote.
    /// </summary>
    public static async Task<int> SeedAgentTemplatesAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var context = (Agents.Infrastructure.AgentsDbContext)Agents(connectionString);
        return await global::PrismRag.Agents.Application.AgentTemplates.SeedAsync(context, cancellationToken).ConfigureAwait(false);
    }
}

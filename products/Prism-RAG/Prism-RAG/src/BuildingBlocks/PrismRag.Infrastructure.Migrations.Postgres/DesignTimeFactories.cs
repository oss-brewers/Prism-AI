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

/// <summary>Builds the access module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class AccessDesignTimeFactory : IDesignTimeDbContextFactory<Access.Infrastructure.AccessDbContext>
{
    /// <inheritdoc />
    public Access.Infrastructure.AccessDbContext CreateDbContext(string[] args) =>
        (Access.Infrastructure.AccessDbContext)ModuleContexts.Access(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>Builds the platform module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class PlatformDesignTimeFactory : IDesignTimeDbContextFactory<Platform.Infrastructure.PlatformDbContext>
{
    /// <inheritdoc />
    public Platform.Infrastructure.PlatformDbContext CreateDbContext(string[] args) =>
        (Platform.Infrastructure.PlatformDbContext)ModuleContexts.Platform(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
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

/// <summary>Builds the connectors module's context for the <c>dotnet ef</c> tool.</summary>
[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class TemplatesDesignTimeFactory : IDesignTimeDbContextFactory<Templates.Infrastructure.TemplatesDbContext>
{
    public Templates.Infrastructure.TemplatesDbContext CreateDbContext(string[] args) =>
        (Templates.Infrastructure.TemplatesDbContext)ModuleContexts.Templates(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

[ExcludeFromCodeCoverage(Justification = "Called by the dotnet-ef tool only, when a developer adds a migration.")]
internal sealed class ConnectorsDesignTimeFactory : IDesignTimeDbContextFactory<Connectors.Infrastructure.ConnectorsDbContext>
{
    /// <inheritdoc />
    public Connectors.Infrastructure.ConnectorsDbContext CreateDbContext(string[] args) =>
        (Connectors.Infrastructure.ConnectorsDbContext)ModuleContexts.Connectors(InfrastructureDesignTimeFactory.DesignTimeConnectionString);
}

/// <summary>
/// The contexts of the modules, for the migrator: a module's context is internal to the module, and this
/// assembly, which holds the module's migrations, is the one that may build it.
/// </summary>
public static class ModuleContexts
{
    /// <summary>The name the identity module's migrations were recorded under, until the Access module took over (C3.4).</summary>
    public const string IdentityModule = "identity";

    /// <summary>The name the access module's migrations are recorded under.</summary>
    public const string AccessModule = "access";

    /// <summary>
    /// The access tables whose <c>workspace_id</c> decides which tenant a credential acts in: a key is found by its prefix
    /// before any tenant scope exists, so it carries no row-level security.
    /// </summary>
    public static IReadOnlyList<string> AccessRoutingTables { get; } = ["api_keys"];

    /// <summary>The name the platform module's migrations are recorded under.</summary>
    public const string PlatformModule = "platform";

    /// <summary>
    /// The platform's tables whose tenant column isolates nothing: the tenants table, keyed by <c>tenant_id</c>, is the
    /// operator's directory of tenants, outside every tenant's scope (C3.5).
    /// </summary>
    public static IReadOnlyList<string> PlatformUnisolatedTables { get; } = ["tenants"];

    /// <summary>The name the models module's migrations were recorded under, until C2.3 removed the module and dropped its tables.</summary>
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

    /// <summary>The name the conversations module's migrations were recorded under, until C3.3 moved the module to Prism AI Studio.</summary>
    public const string ConversationsModule = "conversations";

    /// <summary>The name the agents module's migrations were recorded under, until C3.3 moved the module to Prism AI Studio.</summary>
    public const string AgentsModule = "agents";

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

    /// <summary>The name the templates module's migrations are recorded under.</summary>
    public const string TemplatesModule = "templates";

    /// <summary>The templates module's context on the database, with this assembly's migrations: templates and their versions.</summary>
    public static DbContext Templates(string connectionString) =>
        new Templates.Infrastructure.TemplatesDbContext(
            (DbContextOptions<Templates.Infrastructure.TemplatesDbContext>)new DbContextOptionsBuilder<Templates.Infrastructure.TemplatesDbContext>()
                .UsePrismRagPostgres<Templates.Infrastructure.TemplatesDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the retrieval module's migrations are recorded under.</summary>
    public const string RetrievalModule = "retrieval";

    /// <summary>The retrieval module's context on the database, with this assembly's migrations: evaluation sets, their runs and saved queries.</summary>
    public static DbContext Retrieval(string connectionString) =>
        new Retrieval.Evaluation.RetrievalDbContext(
            (DbContextOptions<Retrieval.Evaluation.RetrievalDbContext>)new DbContextOptionsBuilder<Retrieval.Evaluation.RetrievalDbContext>()
                .UsePrismRagPostgres<Retrieval.Evaluation.RetrievalDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the channels module's migrations were recorded under, until C3.3 moved the module to Prism AI Studio.</summary>
    public const string ChannelsModule = "channels";

    /// <summary>The name the connectors module's migrations are recorded under.</summary>
    public const string ConnectorsModule = "connectors";

    /// <summary>The connectors module's context on the database, with this assembly's migrations: data sources, links, runs and items.</summary>
    public static DbContext Connectors(string connectionString) =>
        new Connectors.Infrastructure.ConnectorsDbContext(
            (DbContextOptions<Connectors.Infrastructure.ConnectorsDbContext>)new DbContextOptionsBuilder<Connectors.Infrastructure.ConnectorsDbContext>()
                .UsePrismRagPostgres<Connectors.Infrastructure.ConnectorsDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The name the AI runtime's migrations were recorded under, until C3.6 deleted the run host.</summary>
    public const string AiRuntimeModule = "ai";

    /// <summary>The knowledge module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Knowledge(string connectionString) =>
        new Knowledge.Infrastructure.KnowledgeDbContext(
            (DbContextOptions<Knowledge.Infrastructure.KnowledgeDbContext>)new DbContextOptionsBuilder<Knowledge.Infrastructure.KnowledgeDbContext>()
                .UsePrismRagPostgres<Knowledge.Infrastructure.KnowledgeDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The platform module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Platform(string connectionString) =>
        new Platform.Infrastructure.PlatformDbContext(
            (DbContextOptions<Platform.Infrastructure.PlatformDbContext>)new DbContextOptionsBuilder<Platform.Infrastructure.PlatformDbContext>()
                .UsePrismRagPostgres<Platform.Infrastructure.PlatformDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);

    /// <summary>The access module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Access(string connectionString) =>
        new Access.Infrastructure.AccessDbContext(
            (DbContextOptions<Access.Infrastructure.AccessDbContext>)new DbContextOptionsBuilder<Access.Infrastructure.AccessDbContext>()
                .UsePrismRagPostgres<Access.Infrastructure.AccessDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);
}

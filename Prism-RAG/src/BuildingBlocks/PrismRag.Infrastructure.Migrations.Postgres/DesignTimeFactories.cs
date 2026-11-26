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
    /// so they carry no row-level security.
    /// </summary>
    public static IReadOnlyList<string> IdentityRoutingTables { get; } = ["workspace_members", "invitations", "api_keys", "embed_tokens"];

    /// <summary>The identity module's context on the database, with this assembly's migrations.</summary>
    public static DbContext Identity(string connectionString) =>
        new Identity.Infrastructure.IdentityDbContext(
            (DbContextOptions<Identity.Infrastructure.IdentityDbContext>)new DbContextOptionsBuilder<Identity.Infrastructure.IdentityDbContext>()
                .UsePrismRagPostgres<Identity.Infrastructure.IdentityDbContext>(connectionString, MigrationsAssembly.Name)
                .Options);
}

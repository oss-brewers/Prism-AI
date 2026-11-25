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

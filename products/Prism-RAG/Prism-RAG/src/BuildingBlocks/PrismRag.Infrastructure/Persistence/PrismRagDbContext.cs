using System.Reflection;
using Microsoft.EntityFrameworkCore;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// What every database context of the product has in common (design document 02, section 3): names in
/// snake case, the row's system version <c>xmin</c> as the concurrency token of every entity, converters for
/// every strongly typed id, JSON documents whose keys are in snake case too, and the outbox (section 8.1). A module does not derive
/// from this directly but from <see cref="ModuleDbContext{TModule}"/>.
/// </summary>
public abstract class PrismRagDbContext : DbContext
{
    /// <summary>Creates the context with the options the registration built.</summary>
    protected PrismRagDbContext(DbContextOptions options)
        : base(options)
    {
    }

    /// <summary>
    /// The assemblies whose strongly typed ids get a converter: the shared kernel's, and the assembly of the
    /// derived context. A module whose ids live elsewhere adds that assembly.
    /// </summary>
    protected virtual IEnumerable<Assembly> IdAssemblies => [typeof(TenantId).Assembly, GetType().Assembly];

    /// <summary>
    /// The workspace the query filter of workspace-owned entities compares with: the current one, or the empty id
    /// outside a scope, which no row has. Public because the filter reads it from the context running the query.
    /// </summary>
    public TenantId WorkspaceFilterValue => WorkspaceScope.CurrentWorkspace ?? default;

    /// <summary>
    /// Whether this context's migrations create the platform's tables, the outbox and the inbox. Only the
    /// infrastructure context's do; every other context maps the outbox, so that its saves write to it, and
    /// leaves it out of its migrations.
    /// </summary>
    protected virtual bool OwnsPlatformTables => false;

    /// <inheritdoc />
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        optionsBuilder.UseSnakeCaseNamingConvention();
    }

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        StronglyTypedIdConvention.Configure(configurationBuilder, IdAssemblies);
        configurationBuilder.Conventions.Add(_ => new JsonColumnConvention());
        configurationBuilder.Conventions.Add(_ => new EnumColumnConvention());
    }

    /// <inheritdoc />
    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ConfigureModel(modelBuilder);
        PlatformTables.Map(modelBuilder, OwnsPlatformTables);
        ConcurrencyToken.Apply(modelBuilder);
        WorkspaceFilter.Apply(modelBuilder, this);
    }

    /// <summary>Maps the entities of the context. The concurrency token and the workspace filter are added afterwards.</summary>
    protected abstract void ConfigureModel(ModelBuilder modelBuilder);
}

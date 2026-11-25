using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>A module whose data the database holds: its name decides the name of its migrations history table.</summary>
public interface IPersistenceModule
{
    /// <summary>The module's name in lower case, such as <c>identity</c>. It is part of table names, so it is an identifier.</summary>
    static abstract string Name { get; }
}

/// <summary>
/// The database context of one module. Every module has its own, mapped to the same database, with a
/// migrations history table of its own (<c>__migrations_&lt;module&gt;</c>), so that each module's
/// migrations are applied and listed apart from the others'. A context maps the entities of its module's
/// assembly and nothing else: another module's table is never mapped, and building a model that tries to
/// fails.
/// </summary>
/// <typeparam name="TModule">The module; its assembly is where the entity configurations are read from.</typeparam>
public abstract class ModuleDbContext<TModule> : PrismRagDbContext
    where TModule : IPersistenceModule
{
    /// <summary>Creates the context with the options the registration built.</summary>
    protected ModuleDbContext(DbContextOptions options)
        : base(options)
    {
    }

    /// <inheritdoc />
    protected override IEnumerable<Assembly> IdAssemblies => base.IdAssemblies.Append(typeof(TModule).Assembly).Distinct();

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Conventions.Add(_ => new ModuleBoundaryConvention(typeof(TModule).Assembly, TModule.Name));
    }

    /// <inheritdoc />
    protected sealed override void ConfigureModel(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TModule).Assembly, type => IsConfigurationOf(type, GetType()));
        ConfigureModule(modelBuilder);
    }

    /// <summary>What a module maps besides its entity configurations, such as the extensions the database must have.</summary>
    protected virtual void ConfigureModule(ModelBuilder modelBuilder)
    {
    }

    /// <summary>
    /// Whether a configuration type belongs to this context. A configuration says which context it is for with
    /// <see cref="EntityConfigurationForAttribute"/>; one without the attribute belongs to every context of its
    /// assembly, which is the usual case of one context per module.
    /// </summary>
    private static bool IsConfigurationOf(Type configuration, Type context)
    {
        var attribute = configuration.GetCustomAttribute<EntityConfigurationForAttribute>();
        return attribute is null || attribute.Context.IsAssignableFrom(context);
    }
}

/// <summary>Names the context an entity configuration belongs to, when an assembly has more than one.</summary>
/// <param name="context">The context type.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EntityConfigurationForAttribute(Type context) : Attribute
{
    /// <summary>The context type.</summary>
    public Type Context { get; } = context;
}

/// <summary>The naming of the migrations history tables.</summary>
public static class MigrationsHistory
{
    /// <summary>The name of a module's migrations history table.</summary>
    /// <param name="module">The module's name: lower-case letters, digits and underscores.</param>
    public static string TableFor(string module)
    {
        SqlIdentifier.Require(module, nameof(module));
        return "__migrations_" + module;
    }
}

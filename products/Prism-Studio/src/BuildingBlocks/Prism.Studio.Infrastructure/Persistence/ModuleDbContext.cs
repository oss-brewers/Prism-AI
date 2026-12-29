using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Ids;

namespace Prism.Studio.Infrastructure.Persistence;

using Error = Prism.Studio.Kernel.Error;
using Result = Prism.Studio.Kernel.Result;

// The EF Core persistence base, forked in part from Prism-RAG's Persistence/* for the Identity module (T4.1; ORIGIN.md): one database
// (PostgreSQL, on the host's NpgsqlDataSource), Studio's schema, snake-case names, strongly typed identifiers as uuid, JSON columns with
// snake-case keys, xmin as the concurrency token, and each module's context mapping only its own entities. Not taken: other dialects,
// partitions, the schema-version guard (Studio's migrator has its own), the auditing, workspace-stamp and outbox interceptors, and the
// workspace query filter: the Identity module's tables carry no workspace (L02, section 9). A context that maps a workspace's table opens
// its transaction through the workspace scope, which a later package adds with the first such context (T4.2).

/// <summary>A module that owns a database context: its name, for messages.</summary>
public interface IPersistenceModule
{
    /// <summary>The module's name, a plain lower-case identifier.</summary>
    static abstract string Name { get; }
}

/// <summary>A module's EF Core context: Studio's schema and conventions, and the entity configurations of the module's assembly.</summary>
/// <typeparam name="TModule">The module.</typeparam>
public abstract class ModuleDbContext<TModule> : DbContext
    where TModule : IPersistenceModule
{
    /// <summary>Studio's schema (L02, section 1).</summary>
    public const string Schema = "prism_studio";

    /// <summary>The context over the given options.</summary>
    protected ModuleDbContext(DbContextOptions options)
        : base(options)
    {
    }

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
        StronglyTypedIdConvention.Configure(configurationBuilder, [typeof(IStronglyTypedId<>).Assembly, typeof(TModule).Assembly]);
        configurationBuilder.Conventions.Add(_ => new JsonColumnConvention());
        configurationBuilder.Conventions.Add(_ => new ModuleBoundaryConvention(typeof(TModule).Assembly, TModule.Name));
    }

    /// <inheritdoc />
    protected sealed override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TModule).Assembly, type => IsConfigurationOf(type, GetType()));
        ConfigureModule(modelBuilder);
        ConcurrencyToken.Apply(modelBuilder);
    }

    /// <summary>What the module configures beyond its entity configurations.</summary>
    protected virtual void ConfigureModule(ModelBuilder modelBuilder)
    {
    }

    private static bool IsConfigurationOf(Type configuration, Type context)
    {
        var attribute = configuration.GetCustomAttribute<EntityConfigurationForAttribute>();
        return attribute is null || attribute.Context.IsAssignableFrom(context);
    }
}

/// <summary>Restricts an entity configuration to one context of an assembly that has several.</summary>
/// <param name="context">The context.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class EntityConfigurationForAttribute(Type context) : Attribute
{
    /// <summary>The context.</summary>
    public Type Context { get; } = context;
}

/// <summary>An interceptor of one module's context.</summary>
/// <typeparam name="TContext">The context.</typeparam>
#pragma warning disable CA1040 // A marker: it says which context the interceptor belongs to.
public interface IModuleInterceptor<TContext> : IInterceptor
    where TContext : DbContext
{
}
#pragma warning restore CA1040

/// <summary>Strongly typed identifiers are stored as their uuid.</summary>
public static class StronglyTypedIdConvention
{
    /// <summary>Converts every identifier type of the given assemblies.</summary>
    public static void Configure(ModelConfigurationBuilder configurationBuilder, IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (var idType in assemblies.Distinct().SelectMany(IdTypesOf))
        {
            configurationBuilder.Properties(idType).HaveConversion(typeof(StronglyTypedIdConverter<>).MakeGenericType(idType));
        }
    }

    /// <summary>The identifier types of an assembly.</summary>
    public static IEnumerable<Type> IdTypesOf(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return assembly.GetTypes().Where(type =>
            type is { IsValueType: true, IsGenericTypeDefinition: false }
            && type.GetInterfaces().Any(contract => contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IStronglyTypedId<>)
                && contract.GetGenericArguments()[0] == type));
    }
}

/// <summary>An identifier to and from its uuid.</summary>
/// <typeparam name="TId">The identifier.</typeparam>
public sealed class StronglyTypedIdConverter<TId> : ValueConverter<TId, Guid>
    where TId : struct, IStronglyTypedId<TId>
{
    /// <summary>The converter.</summary>
    public StronglyTypedIdConverter()
        : base(id => ToGuid(id), value => FromGuid(value))
    {
    }

    // An expression tree cannot call a static member of an interface, so the lambdas above call these.
    private static Guid ToGuid(TId id) => id.Value;

    private static TId FromGuid(Guid value) => TId.FromGuid(value);
}

/// <summary>PostgreSQL's <c>xmin</c> as every entity's concurrency token: a change to a row someone else changed meanwhile fails.</summary>
public static class ConcurrencyToken
{
    /// <summary>The shadow property's name.</summary>
    public const string PropertyName = "xmin";

    /// <summary>Adds the token to every entity with a key and a table.</summary>
    public static void Apply(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (entityType.IsOwned() || entityType.HasSharedClrType || entityType.FindPrimaryKey() is null || entityType.GetTableName() is null
                || entityType.ClrType.IsDefined(typeof(AppendOnlyRowAttribute), inherit: false))
            {
                continue;
            }

            modelBuilder.Entity(entityType.ClrType).Property<uint>(PropertyName).IsRowVersion().HasColumnName(PropertyName).HasColumnType("xid");
        }
    }
}

/// <summary>A row that is only ever inserted, so needs no concurrency token.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AppendOnlyRowAttribute : Attribute;

/// <summary>The keys of a JSON column's document are snake case, as the columns are.</summary>
public sealed class JsonColumnConvention : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().Where(type => type.IsMappedToJson()))
        {
            if (entityType.FindOwnership() is { } ownership && ownership.PrincipalEntityType.IsMappedToJson())
            {
                entityType.Builder.HasJsonPropertyName(SnakeCase.Of(ownership.PrincipalToDependent!.Name));
            }

            foreach (var property in entityType.GetDeclaredProperties().Where(property => !property.IsKey() && !property.IsShadowProperty()))
            {
                property.Builder.HasJsonPropertyName(SnakeCase.Of(property.Name));
            }
        }
    }
}

/// <summary>A module's context maps its own entities only; another module's data is reached through that module's contracts.</summary>
/// <param name="moduleAssembly">The module's assembly.</param>
/// <param name="module">The module's name.</param>
public sealed class ModuleBoundaryConvention(Assembly moduleAssembly, string module) : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        var foreign = modelBuilder.Metadata.GetEntityTypes()
            .Where(type => !type.HasSharedClrType && type.ClrType.Assembly != moduleAssembly)
            .Select(type => type.ClrType.FullName)
            .ToList();
        if (foreign.Count > 0)
        {
            throw new InvalidOperationException($"The context of the module '{module}' maps {string.Join(", ", foreign)}, which belong to another assembly.");
        }
    }
}

/// <summary>A name in snake case: <c>HTTPServer</c> becomes <c>http_server</c>.</summary>
public static class SnakeCase
{
    /// <summary>The name in snake case.</summary>
    public static string Of(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var current = name[i];
            if (char.IsUpper(current))
            {
                var previous = i > 0 ? name[i - 1] : '\0';
                var next = i + 1 < name.Length ? name[i + 1] : '\0';
                if (i > 0 && previous != '_' && (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && char.IsLower(next))))
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(current));
            }
            else
            {
                builder.Append(current);
            }
        }

        return builder.ToString();
    }
}

/// <summary>Saves a module's changes as one unit; the dispatcher's unit of work behaviour calls it after a command succeeds.</summary>
public interface IUnitOfWork
{
    /// <summary>Whether there is anything to save.</summary>
    bool HasChanges { get; }

    /// <summary>Saves; a row that changed after it was read fails with <see cref="PersistenceErrors.StaleCode"/>.</summary>
    Task<Result> SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Forgets every change.</summary>
    void DiscardChanges();
}

/// <summary>The unit of work of one context.</summary>
/// <typeparam name="TContext">The context.</typeparam>
public sealed class UnitOfWork<TContext>(TContext context) : IUnitOfWork
    where TContext : DbContext
{
    /// <inheritdoc />
    public bool HasChanges => context.ChangeTracker.HasChanges();

    /// <inheritdoc />
    public async Task<Result> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException exception)
        {
            return PersistenceErrors.From(exception);
        }
    }

    /// <inheritdoc />
    public void DiscardChanges() => context.ChangeTracker.Clear();
}

/// <summary>The errors of saving.</summary>
public static class PersistenceErrors
{
    /// <summary>A row changed after it was read.</summary>
    public const string StaleCode = "persistence.stale";

    /// <summary>The error of a concurrency failure.</summary>
    public static Error From(DbUpdateConcurrencyException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var what = exception.Entries.Count == 0
            ? "The record"
            : string.Join(", ", exception.Entries.Select(entry => entry.Metadata.DisplayName()).Distinct(StringComparer.Ordinal));
        return Error.PreconditionFailed(StaleCode, $"{what} changed after it was read. Read it again and repeat the change.");
    }
}

/// <summary>Registers a module's context.</summary>
public static class PersistenceServiceCollectionExtensions
{
    /// <summary>Adds the context on the host's <see cref="NpgsqlDataSource"/>, its unit of work, and the module's own interceptors.</summary>
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDbContext<TContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()).AddInterceptors(provider.GetServices<IModuleInterceptor<TContext>>()));
        services.TryAddScoped<UnitOfWork<TContext>>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IUnitOfWork, UnitOfWork<TContext>>(provider => provider.GetRequiredService<UnitOfWork<TContext>>()));
        return services;
    }
}

/// <summary>Owned documents stored as a JSON column named in snake case.</summary>
public static class JsonColumnExtensions
{
    /// <summary>Maps a navigation to a JSON column.</summary>
    public static EntityTypeBuilder<TEntity> OwnsJson<TEntity, TDocument>(this EntityTypeBuilder<TEntity> builder,
        System.Linq.Expressions.Expression<Func<TEntity, TDocument?>> navigation, Action<OwnedNavigationBuilder<TEntity, TDocument>>? configure = null)
        where TEntity : class
        where TDocument : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(navigation);
        var name = navigation.Body is System.Linq.Expressions.MemberExpression member
            ? member.Member.Name
            : throw new ArgumentException("The navigation must be a property of the entity, such as entity => entity.Settings.", nameof(navigation));
        return builder.OwnsOne(navigation, owned =>
        {
            owned.ToJson(SnakeCase.Of(name));
            configure?.Invoke(owned);
        });
    }
}

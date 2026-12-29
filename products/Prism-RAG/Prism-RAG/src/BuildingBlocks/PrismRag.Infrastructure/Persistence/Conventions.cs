using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>Gives every strongly typed id a converter to and from <see cref="Guid"/>, so that it is stored as <c>uuid</c>.</summary>
public static class StronglyTypedIdConvention
{
    /// <summary>Registers a converter for every strongly typed id declared in the given assemblies.</summary>
    /// <param name="configurationBuilder">The builder of the model's conventions.</param>
    /// <param name="assemblies">The assemblies to look in.</param>
    public static void Configure(ModelConfigurationBuilder configurationBuilder, IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);
        ArgumentNullException.ThrowIfNull(assemblies);

        foreach (var idType in assemblies.Distinct().SelectMany(IdTypesOf))
        {
            configurationBuilder.Properties(idType).HaveConversion(typeof(StronglyTypedIdConverter<>).MakeGenericType(idType));
        }

        // The tenant is a string (C6.1): a text column of at most 64 characters.
        configurationBuilder.Properties<TenantId>().HaveConversion<TenantIdConverter>().HaveMaxLength(TenantId.MaximumLength);
    }

    /// <summary>The strongly typed ids declared in an assembly.</summary>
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

/// <summary>Stores a strongly typed id as the <see cref="Guid"/> it wraps.</summary>
/// <typeparam name="TId">The id type.</typeparam>
public sealed class StronglyTypedIdConverter<TId> : ValueConverter<TId, Guid>
    where TId : struct, IStronglyTypedId<TId>
{
    /// <summary>Creates the converter.</summary>
    public StronglyTypedIdConverter()
        : base(id => ToGuid(id), value => FromGuid(value))
    {
    }

    // An expression tree cannot call a static member of an interface, so the lambdas above call these.
    private static Guid ToGuid(TId id) => id.Value;

    private static TId FromGuid(Guid value) => TId.FromGuid(value);
}

/// <summary>A tenant as the text of its column (C6.1); the default tenant, which names none, is the empty text, as it was the empty Guid.</summary>
public sealed class TenantIdConverter : ValueConverter<TenantId, string>
{
    /// <summary>The converter.</summary>
    public TenantIdConverter()
        : base(tenant => tenant.Value, value => string.IsNullOrEmpty(value) ? default : new TenantId(value))
    {
    }
}

/// <summary>
/// The row version every entity carries: PostgreSQL's <c>xmin</c> system column, which changes with every
/// update of the row. It is a shadow property, so entities need not declare it, and it is what the API
/// gives out as an entity tag (design document 02, section 3).
/// </summary>
public static class ConcurrencyToken
{
    /// <summary>The name of the shadow property: the column's own, which no entity has a property of.</summary>
    public const string PropertyName = "xmin";

    /// <summary>The system column it maps to.</summary>
    public const string ColumnName = "xmin";

    /// <summary>Adds the token to every entity type that has a table of its own and a key, but an <see cref="AppendOnlyRowAttribute">append-only row</see>.</summary>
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

            modelBuilder.Entity(entityType.ClrType)
                .Property<uint>(PropertyName)
                .IsRowVersion()
                .HasColumnName(ColumnName)
                .HasColumnType("xid");
        }
    }

    /// <summary>The token of a tracked entity as it was read, or null when the entity has none.</summary>
    public static uint? Of(DbContext context, object entity)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entity);
        var entry = context.Entry(entity);
        return entry.Metadata.FindProperty(PropertyName) is null ? null : (uint?)entry.Property(PropertyName).OriginalValue;
    }
}

/// <summary>
/// A row that is written once and never changed, such as an event of a table partitioned by month. It carries no row
/// version: nothing updates it, and PostgreSQL cannot return the system column from an insert into a partitioned table.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AppendOnlyRowAttribute : Attribute;

/// <summary>A document stored in a <c>jsonb</c> column. Its shape is versioned, so that old documents can be read after it changes.</summary>
public interface IVersionedDocument
{
    /// <summary>The version of the document's shape. It is stored with the document as <c>schema_version</c>.</summary>
    int SchemaVersion { get; }
}

/// <summary>Maps a typed object to a <c>jsonb</c> column.</summary>
public static class JsonColumnExtensions
{
    /// <summary>
    /// Stores a navigation to a typed document as a <c>jsonb</c> column named after the navigation in snake
    /// case. The document's keys are in snake case too (<see cref="JsonColumnConvention"/>).
    /// </summary>
    public static EntityTypeBuilder<TEntity> OwnsJson<TEntity, TDocument>(
        this EntityTypeBuilder<TEntity> builder,
        System.Linq.Expressions.Expression<Func<TEntity, TDocument?>> navigation,
        Action<OwnedNavigationBuilder<TEntity, TDocument>>? configure = null)
        where TEntity : class
        where TDocument : class, IVersionedDocument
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

/// <summary>Gives the properties of documents stored as JSON keys in snake case, like the columns of the tables.</summary>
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
                // A document nested in another: its key in the outer document.
                entityType.Builder.HasJsonPropertyName(SnakeCase.Of(ownership.PrincipalToDependent!.Name));
            }

            foreach (var property in entityType.GetDeclaredProperties().Where(property => !property.IsKey() && !property.IsShadowProperty()))
            {
                property.Builder.HasJsonPropertyName(SnakeCase.Of(property.Name));
            }
        }
    }
}

/// <summary>Turns a name like <c>CreatedAt</c> into <c>created_at</c>, the way the naming convention names columns.</summary>
public static class SnakeCase
{
    /// <summary>The snake-case form of a name.</summary>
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
                // A boundary before an upper-case letter that follows a lower-case letter or a digit, and before the
                // last letter of a run of capitals that starts a new word ("HTTPServer" -> "http_server").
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

/// <summary>A context of one module maps the entities of that module and of no other.</summary>
/// <param name="moduleAssembly">The assembly of the module.</param>
/// <param name="module">The module's name, for the message.</param>
public sealed class ModuleBoundaryConvention(Assembly moduleAssembly, string module) : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        var foreign = modelBuilder.Metadata.GetEntityTypes()
            .Where(type => !type.HasSharedClrType && type.ClrType.Assembly != moduleAssembly && !Messaging.PlatformTables.Types.Contains(type.ClrType))
            .Select(type => type.ClrType.FullName)
            .ToList();
        if (foreign.Count > 0)
        {
            throw new InvalidOperationException(
                $"The context of the module '{module}' maps {string.Join(", ", foreign)}, which belong to another assembly. "
                + "A module's context maps its own entities only; another module's data is reached through that module's contracts.");
        }
    }
}

/// <summary>Checks names that become part of SQL text, where they cannot be passed as parameters.</summary>
public static class SqlIdentifier
{
    /// <summary>Throws unless the name is a plain lower-case identifier: a letter or underscore, then letters, digits and underscores, 63 at most.</summary>
    public static string Require(string name, string parameterName)
    {
        ArgumentException.ThrowIfNullOrEmpty(name, parameterName);
        var valid = name.Length <= 63
            && (name[0] is (>= 'a' and <= 'z') or '_')
            && name.All(character => character is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');
        return valid
            ? name
            : throw new ArgumentException($"'{name}' is not a plain lower-case identifier.", parameterName);
    }
}

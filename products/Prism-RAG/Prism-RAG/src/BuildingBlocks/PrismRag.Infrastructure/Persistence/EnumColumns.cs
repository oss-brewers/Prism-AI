using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PrismRag.SharedKernel;

namespace PrismRag.Infrastructure.Persistence;

/// <summary>
/// How an enumeration is stored (L02, section 1): <c>text</c> in lower case with underscores, the snake-case form of the
/// member's name. A raw SQL statement that names a value writes it with <see cref="Name{TEnum}"/>.
/// </summary>
public static class StoredEnum
{
    /// <summary>The stored form of a value, such as <c>storage_bytes</c> for <c>StorageBytes</c>.</summary>
    public static string Name<TEnum>(TEnum value)
        where TEnum : struct, Enum => Forms<TEnum>.Names.GetOrAdd(value, static member => SnakeCase.Of(member.ToString()));

    /// <summary>The value of a stored form; the older Pascal-case form reads too.</summary>
    /// <exception cref="InvalidOperationException">The text is no value of the enumeration.</exception>
    public static TEnum Parse<TEnum>(string text)
        where TEnum : struct, Enum =>
        Forms<TEnum>.Values.TryGetValue(text, out var value) || Forms<TEnum>.Values.TryGetValue(SnakeCase.Of(text), out value)
            ? value
            : throw new InvalidOperationException($"'{text}' is not a value of {typeof(TEnum).Name}.");

    /// <summary>The converter that stores an enumeration's values in that form.</summary>
    public static ValueConverter ConverterFor(Type enumType)
    {
        ArgumentNullException.ThrowIfNull(enumType);
        return enumType == typeof(SharingScope)
            ? new SharingColumnConverter()
            : (ValueConverter)Activator.CreateInstance(typeof(StoredEnumConverter<>).MakeGenericType(enumType))!;
    }

    // The forms of one enumeration, computed once.
    private static class Forms<TEnum>
        where TEnum : struct, Enum
    {
        public static readonly ConcurrentDictionary<TEnum, string> Names = new();

        public static readonly Dictionary<string, TEnum> Values = Enum.GetValues<TEnum>()
            .GroupBy(value => SnakeCase.Of(value.ToString()), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Stores an enumeration as the snake-case form of its members' names, and reads it back ignoring case.</summary>
/// <typeparam name="TEnum">The enumeration.</typeparam>
public sealed class StoredEnumConverter<TEnum> : ValueConverter<TEnum, string>
    where TEnum : struct, Enum
{
    /// <summary>Creates the converter.</summary>
    public StoredEnumConverter()
        : base(value => StoredEnum.Name(value), text => StoredEnum.Parse<TEnum>(text))
    {
    }
}

/// <summary>Stores a sharing scope as <c>sharing</c> (L02, section 1): <c>private</c> or <c>tenant</c>.</summary>
public sealed class SharingColumnConverter : ValueConverter<SharingScope, string>
{
    /// <summary>The column's name.</summary>
    public const string Column = "sharing";

    /// <summary>Creates the converter.</summary>
    public SharingColumnConverter()
        : base(scope => scope == SharingScope.Workspace ? "tenant" : "private", text => text == "tenant" || text == "workspace" ? SharingScope.Workspace : SharingScope.Private)
    {
    }
}

/// <summary>The values a text column may hold, which <see cref="EnumColumnConvention"/> turns into a check constraint.</summary>
public static class EnumColumnExtensions
{
    /// <summary>The annotation that holds the values.</summary>
    public const string ValuesAnnotation = "PrismRag:Values";

    /// <summary>Restricts a text column to the values given (L02, section 1); null stays allowed in a nullable column.</summary>
    public static PropertyBuilder<TText> IsOneOf<TText>(this PropertyBuilder<TText> property, params string[] values)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.HasAnnotation(ValuesAnnotation, string.Join('\u001f', values));
    }
}

/// <summary>
/// Stores every enumeration column as text with a check constraint of its values (L02, section 1; C7.1): a column mapped
/// with the default converter, or none, takes <see cref="StoredEnum"/>'s form; one with a converter of its own keeps it,
/// and its constraint lists what that converter writes. A sharing scope is the column <c>sharing</c>. Documents stored as
/// JSON keep their own forms.
/// </summary>
public sealed class EnumColumnConvention : IModelFinalizingConvention
{
    /// <inheritdoc />
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().Where(type => !type.IsMappedToJson() && type.GetTableName() is not null))
        {
            foreach (var property in entityType.GetDeclaredProperties())
            {
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (type == typeof(string) && property.FindAnnotation(EnumColumnExtensions.ValuesAnnotation)?.Value is string listed)
                {
                    Check(entityType, property, listed.Split('\u001f'));
                    continue;
                }

                if (!type.IsEnum)
                {
                    continue;
                }

                var converter = property.GetValueConverter();
                if (type == typeof(SharingScope))
                {
                    converter = new SharingColumnConverter();
                    property.Builder.HasConversion(converter);
                    property.Builder.HasColumnName(SharingColumnConverter.Column);
                    property.Builder.HasMaxLength(10);
                }
                else if (converter is null || converter.GetType().IsGenericType && converter.GetType().GetGenericTypeDefinition() == typeof(EnumToStringConverter<>))
                {
                    converter = StoredEnum.ConverterFor(type);
                    property.Builder.HasConversion(converter);
                }

                if (converter.ProviderClrType != typeof(string))
                {
                    continue;
                }

                Check(entityType, property, Enum.GetValues(type).Cast<object>().Select(value => (string)converter.ConvertToProvider(value)!));
            }
        }
    }

    // The check constraint of a column's values, named ck_<table>_<column>.
    private static void Check(IConventionEntityType entityType, IConventionProperty property, IEnumerable<string> values)
    {
        var column = property.GetColumnName() is { } named && named != property.Name ? named : SnakeCase.Of(property.Name);
        var table = entityType.GetTableName()!;
        var listed = values.Distinct(StringComparer.Ordinal).Select(value => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'");
        entityType.Builder.HasCheckConstraint($"ck_{table}_{column}", $"{column} IN ({string.Join(", ", listed)})");
    }
}

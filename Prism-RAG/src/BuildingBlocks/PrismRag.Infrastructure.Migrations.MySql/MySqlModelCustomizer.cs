using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Infrastructure.Migrations.MySql;

/// <summary>
/// Adapts the model every context builds for PostgreSQL to MySQL 8.4, so that one model serves both providers and the
/// MySQL migrations are generated from it (design document 02, section 10). After the context's own configuration:
/// <list type="bullet">
/// <item>PostgreSQL's annotations go (extensions, index methods, identity columns); <c>jsonb</c> becomes <c>json</c>; arrays become JSON documents; <c>citext</c> becomes a string compared without case (<see cref="CaseInsensitiveCollation"/>), every other string compared byte for byte (<see cref="BinaryCollation"/>), as PostgreSQL compares them.</item>
/// <item>The row version, PostgreSQL's <c>xmin</c>, becomes the column <c>row_version</c> the application keeps (<see cref="MySqlRowVersionInterceptor"/>).</item>
/// <item>Sequences become auto-increment columns.</item>
/// <item>A string in a key or an index has a bounded length (<see cref="IndexedStringLength"/>), which MySQL needs to index it; an index on a JSON document goes, since MySQL cannot index one.</item>
/// <item>MySQL has no partial indexes and no <c>NULLS NOT DISTINCT</c>: a filter is dropped from an index that is not unique, and from a unique index whose filter only leaves out the rows with a null in the key (which never collide); any other unique index with a filter, and a unique index whose nulls are not distinct, leaves the model, and the migration creates it over expressions (<see cref="MigrationBuilderExtensions.CreateFilteredUniqueIndex"/>).</item>
/// </list>
/// </summary>
/// <param name="dependencies">The customizer's dependencies.</param>
public sealed class MySqlModelCustomizer(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    /// <summary>The collation of strings: binary, as PostgreSQL compares text.</summary>
    public const string BinaryCollation = "utf8mb4_bin";

    /// <summary>The collation of PostgreSQL's <c>citext</c> columns: without case, with accents.</summary>
    public const string CaseInsensitiveCollation = "utf8mb4_0900_as_ci";

    /// <summary>The length of a string in a key or an index that sets none: four bytes a character keeps three of them under MySQL's 3,072 bytes of a key.</summary>
    public const int IndexedStringLength = 255;

    /// <summary>The annotation that lists, on the model, the unique indexes with a filter or with nulls not distinct that the migrations create over expressions.</summary>
    public const string FilteredUniqueIndexesAnnotation = "PrismRagMySql:FilteredUniqueIndexes";

    private const string NpgsqlPrefix = "Npgsql:";

    /// <inheritdoc />
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.Customize(modelBuilder, context);
        Adapt(modelBuilder);
    }

    /// <summary>Adapts a model built for PostgreSQL to MySQL. Public so that a test can adapt a model of its own.</summary>
    public static void Adapt(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        var model = modelBuilder.Model;
        RemoveNpgsqlAnnotations(model);
        foreach (var sequence in model.GetSequences().ToList())
        {
            model.RemoveSequence(sequence.Name, sequence.Schema);
        }

        var filtered = new List<string>();
        foreach (var entityType in model.GetEntityTypes().ToList())
        {
            RemoveNpgsqlAnnotations(entityType);
            foreach (var property in entityType.GetDeclaredProperties().ToList())
            {
                AdaptProperty(property);
            }

            foreach (var index in entityType.GetDeclaredIndexes().ToList())
            {
                AdaptIndex(entityType, index, filtered);
            }

            foreach (var key in entityType.GetDeclaredKeys())
            {
                RemoveNpgsqlAnnotations(key);
                BoundStrings(key.Properties);
            }

            foreach (var foreignKey in entityType.GetDeclaredForeignKeys())
            {
                BoundStrings(foreignKey.Properties);
            }
        }

        if (filtered.Count > 0)
        {
            model.SetAnnotation(FilteredUniqueIndexesAnnotation, string.Join("; ", filtered.Order(StringComparer.Ordinal)));
        }
    }

    private static void AdaptProperty(IMutableProperty property)
    {
        var identity = property.FindAnnotation(NpgsqlPrefix + "ValueGenerationStrategy") is { Value: not null } strategy
            && strategy.Value.ToString()!.StartsWith("Identity", StringComparison.Ordinal);
        RemoveNpgsqlAnnotations(property);
        var columnType = property.GetColumnType();

        if (property.Name == ConcurrencyToken.PropertyName)
        {
            property.ValueGenerated = ValueGenerated.Never;
            property.IsConcurrencyToken = true;
            property.SetColumnType(null);
            property.SetColumnName("row_version");
            return;
        }

        if (identity || (property.GetDefaultValueSql() is { } defaultSql && defaultSql.StartsWith("nextval(", StringComparison.Ordinal)))
        {
            // An identity column or a sequence of PostgreSQL: MySQL numbers the rows of the table itself, in a column that
            // must lead a key of the table as it is created; the numbers are unique, so a column outside the primary key
            // becomes an alternate key.
            property.SetDefaultValueSql(null);
            property.ValueGenerated = ValueGenerated.OnAdd;
            property.SetValueGenerationStrategy(Microsoft.EntityFrameworkCore.Metadata.MySqlValueGenerationStrategy.IdentityColumn);
            var entityType = (IMutableEntityType)property.DeclaringType;
            if (!entityType.GetKeys().Any(key => key.Properties[0] == property))
            {
                entityType.AddKey(property);
            }
        }

        if ((Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) == typeof(JsonElement) && property.GetValueConverter() is null)
        {
            // Npgsql reads and writes a JsonElement itself; MySQL's provider is given the document's text.
            property.SetValueConverter(JsonElementText.Converter);
            property.SetValueComparer(JsonElementText.Comparer);
            property.SetColumnType("json");
            return;
        }

        switch (columnType)
        {
            case "jsonb":
                property.SetColumnType("json");
                break;
            case "citext":
                property.SetColumnType(null);
                property.SetCollation(CaseInsensitiveCollation);
                return;
            case { } array when array.EndsWith("[]", StringComparison.Ordinal):
                // A primitive collection: MySQL keeps it as a JSON document.
                property.SetColumnType("json");
                break;
            default:
                break;
        }

        if (property.ClrType == typeof(string) && property.GetColumnType() is null && !property.DeclaringType.IsMappedToJson())
        {
            property.SetCollation(BinaryCollation);
        }
    }

    private static void AdaptIndex(IMutableEntityType entityType, IMutableIndex index, List<string> special)
    {
        var nullsNotDistinct = index.FindAnnotation(NpgsqlPrefix + "NullsDistinct") is { Value: false };
        RemoveNpgsqlAnnotations(index);
        if (index.Properties.Any(property => property.GetColumnType() == "json"))
        {
            entityType.RemoveIndex(index);
            return;
        }

        BoundStrings(index.Properties);
        LimitKeyLength(index);
        var filter = index.GetFilter();
        if (filter is not null && (!index.IsUnique || OnlyLeavesOutNulls(index, filter)))
        {
            index.SetFilter(null);
            filter = null;
        }

        var coalesced = nullsNotDistinct && index.IsUnique ? index.Properties.Where(property => property.IsNullable).ToList() : [];
        if (filter is null && coalesced.Count == 0)
        {
            return;
        }

        // MySQL can say neither a filter nor NULLS NOT DISTINCT: the migration creates the index over expressions.
        var table = entityType.GetTableName()!;
        var store = StoreObjectIdentifier.Table(table, entityType.GetSchema());
        var name = index.GetDatabaseName() ?? index.Name ?? table;
        var columns = string.Join(", ", index.Properties.Select(property => property.GetColumnName(store)));
        var entry = $"{table}.{name} ({columns})";
        if (coalesced.Count > 0)
        {
            entry += $" NULLS NOT DISTINCT ({string.Join(", ", coalesced.Select(property => property.GetColumnName(store)))})";
        }

        if (filter is not null)
        {
            entry += $" WHERE {filter}";
        }

        special.Add(entry);
        entityType.RemoveIndex(index);
    }

    // "run_id IS NOT NULL" over one of the index's columns: a unique index of MySQL never compares a key with a null in it.
    private static bool OnlyLeavesOutNulls(IMutableIndex index, string filter) =>
        index.Properties.Any(property => string.Equals(filter.Trim(), $"{property.GetColumnName()} IS NOT NULL", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Indexes the leading characters of the strings of an index whose columns pass MySQL's 3,072 bytes of a key (four
    /// bytes a character): the other columns whole (36 bytes at most each), the strings sharing what is left. A unique index over such a prefix
    /// refuses two values that differ only past it, which is stricter than PostgreSQL and never admits a duplicate.
    /// </summary>
    private static void LimitKeyLength(IMutableIndex index)
    {
        const int MaximumKeyBytes = 3072;
        var strings = index.Properties.Where(property => property.ClrType == typeof(string) && property.GetMaxLength() is not null).ToList();
        // A GUID is 36 ASCII characters; every other column a key here holds is shorter, and is counted as one.
        var fixedBytes = index.Properties.Except(strings).Count() * 36;
        if (strings.Count == 0 || fixedBytes + strings.Sum(property => property.GetMaxLength()!.Value * 4) <= MaximumKeyBytes)
        {
            return;
        }

        var share = (MaximumKeyBytes - fixedBytes) / strings.Count / 4;
        index.SetPrefixLength([.. index.Properties.Select(property => strings.Contains(property) && property.GetMaxLength() > share ? share : 0)]);
    }

    private static void BoundStrings(IEnumerable<IMutableProperty> properties)
    {
        foreach (var property in properties.Where(property => property.ClrType == typeof(string) && property.GetMaxLength() is null && property.GetColumnType() is null))
        {
            property.SetMaxLength(IndexedStringLength);
        }
    }

    private static void RemoveNpgsqlAnnotations(IMutableAnnotatable annotatable)
    {
        foreach (var annotation in annotatable.GetAnnotations().Where(annotation => annotation.Name.StartsWith(NpgsqlPrefix, StringComparison.Ordinal)).ToList())
        {
            annotatable.RemoveAnnotation(annotation.Name);
        }
    }
}

/// <summary>Stores a <see cref="JsonElement"/> as its text in a <c>json</c> column of MySQL.</summary>
internal static class JsonElementText
{
    /// <summary>The converter to and from the document's text.</summary>
    public static ValueConverter<JsonElement, string> Converter { get; } = new(element => element.GetRawText(), text => Parse(text));

    /// <summary>Compares documents by their text, as they were read or set.</summary>
    public static ValueComparer<JsonElement> Comparer { get; } = new(
        (left, right) => left.GetRawText() == right.GetRawText(),
        element => element.GetRawText().GetHashCode(StringComparison.Ordinal),
        element => Parse(element.GetRawText()));

    private static JsonElement Parse(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }
}

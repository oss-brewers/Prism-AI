using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PrismRag.Infrastructure.Migrations.Postgres;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.Migrator.Tests;

/// <summary>
/// Every enumeration column of every module is text in lower case with underscores, held by a check constraint of its
/// values, and a sharing scope is the column <c>sharing</c> of <c>private</c> or <c>tenant</c> (L02, section 1; C7.1). The
/// models are built without a database; that the database refuses a value out of range is <c>EnumerationConstraintTests</c>'.
/// </summary>
[Trait("Category", "Unit")]
public sealed class EnumerationColumnTests
{
    private const string Connection = InfrastructureDesignTimeFactory.DesignTimeConnectionString;

    public static TheoryData<string> Modules { get; } = ["access", "platform", "knowledge", "ingestion", "compilation", "memory", "templates", "retrieval", "connectors"];

    private static DbContext Context(string module) => module switch
    {
        "access" => ModuleContexts.Access(Connection),
        "platform" => ModuleContexts.Platform(Connection),
        "knowledge" => ModuleContexts.Knowledge(Connection),
        "ingestion" => ModuleContexts.Ingestion(Connection),
        "compilation" => ModuleContexts.Compilation(Connection),
        "memory" => ModuleContexts.Memory(Connection),
        "templates" => ModuleContexts.Templates(Connection),
        "retrieval" => ModuleContexts.Retrieval(Connection),
        _ => ModuleContexts.Connectors(Connection),
    };

    // Check constraints are kept in the design-time model only.
    private static IModel DesignModel(DbContext context) => context.GetService<IDesignTimeModel>().Model;

    private static IEnumerable<(IEntityType Entity, IProperty Property)> EnumColumns(DbContext context) =>
        from entity in DesignModel(context).GetEntityTypes()
        where entity.GetTableName() is not null && !entity.IsMappedToJson()
        from property in entity.GetDeclaredProperties()
        let type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType
        where type.IsEnum
        select (entity, property);

    [Theory]
    [MemberData(nameof(Modules))]
    public void Every_enumeration_column__is_lower_case_text_with_a_check_of_its_values(string module)
    {
        using var context = Context(module);

        foreach (var (entity, property) in EnumColumns(context))
        {
            var converter = property.GetTypeMapping().Converter;
            converter.Should().NotBeNull($"{entity.GetTableName()}.{property.Name} is stored as text");
            converter!.ProviderClrType.Should().Be(typeof(string));
            var stored = Enum.GetValues(Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType).Cast<object>().Select(value => (string)converter.ConvertToProvider(value)!).ToList();
            stored.Should().OnlyContain(value => value == value.ToLowerInvariant(), $"{entity.GetTableName()}.{property.Name} is in lower case");
            var column = property.GetColumnName();
            entity.GetCheckConstraints().Should().Contain(check => check.Sql.StartsWith(column + " IN (", StringComparison.Ordinal) && stored.All(value => check.Sql.Contains($"'{value}'", StringComparison.Ordinal)),
                $"{entity.GetTableName()}.{column} has a check of its values");
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    public void A_sharing_scope__is_the_column_sharing__of_private_or_tenant(string module)
    {
        using var context = Context(module);

        foreach (var (entity, property) in EnumColumns(context).Where(column => (Nullable.GetUnderlyingType(column.Property.ClrType) ?? column.Property.ClrType) == typeof(SharedKernel.SharingScope)))
        {
            property.GetColumnName().Should().Be("sharing", entity.GetTableName());
            entity.GetCheckConstraints().Should().Contain(check => check.Sql == "sharing IN ('private', 'tenant')");
        }
    }

    [Fact]
    public void A_raw_statement__names_a_value_as_the_column_stores_it()
    {
        StoredEnum.Name(TestKind.StorageBytes).Should().Be("storage_bytes");
        StoredEnum.Name(TestKind.Documents).Should().Be("documents");
        StoredEnumConverter<TestKind>.Read("StorageBytes").Should().Be(TestKind.StorageBytes, "a value written in the older form still reads");
    }

    [Fact]
    public void The_connector_columns_of_L02__are_checked__and_data_source_names_are_unique()
    {
        using var context = ModuleContexts.Connectors(Connection);
        var sources = DesignModel(context).GetEntityTypes().Single(entity => entity.GetTableName() == "data_sources");

        sources.GetCheckConstraints().Select(check => check.Sql).Should().Contain(
            "status IN ('active', 'paused', 'needs_authorization')",
            "auth_method IN ('none', 'api_key', 'basic', 'oauth', 'service_account')");
        sources.FindProperty("OAuthPending")!.GetColumnName().Should().Be("oauth_pending");
        sources.GetIndexes().Should().Contain(index => index.IsUnique && index.GetDatabaseName() == "ux_data_sources_name");
    }

    private enum TestKind
    {
        Documents,
        StorageBytes,
    }
}

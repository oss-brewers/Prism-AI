using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Persistence;

[Trait("Category", "Unit")]
public sealed class StronglyTypedIdConventionTests
{
    private static IEntityType WidgetType()
    {
        using var context = TestDbContext.Offline();
        return context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Widget))!;
    }

    [Fact]
    public void Convention__id_properties__get_converters()
    {
        var widget = WidgetType();

        widget.FindProperty(nameof(Widget.Id))!.GetValueConverter().Should().BeOfType<StronglyTypedIdConverter<WidgetId>>();
        widget.FindProperty(nameof(Widget.Workspace))!.GetValueConverter().Should().BeOfType<TenantIdConverter>();
        widget.FindProperty(nameof(Widget.Id))!.GetColumnType().Should().Be("uuid");
    }

    [Fact]
    public void Convention__nullable_id__gets_a_converter_and_stays_nullable()
    {
        var parent = WidgetType().FindProperty(nameof(Widget.ParentId))!;

        parent.GetValueConverter().Should().BeOfType<StronglyTypedIdConverter<WidgetId>>();
        parent.IsNullable.Should().BeTrue();
    }

    [Fact]
    public void Converter__round_trip__keeps_the_value()
    {
        var converter = new StronglyTypedIdConverter<WidgetId>();
        var id = WidgetId.New();

        var stored = (Guid)converter.ConvertToProvider(id)!;
        var read = (WidgetId)converter.ConvertFromProvider(stored)!;

        stored.Should().Be(id.Value);
        read.Should().Be(id);
    }

    [Fact]
    public void IdTypesOf__shared_kernel__finds_its_ids_and_nothing_else()
    {
        var ids = StronglyTypedIdConvention.IdTypesOf(typeof(TenantId).Assembly).ToList();

        ids.Should().Contain([typeof(UserId), typeof(DatasetId), typeof(DocumentId), typeof(RunId)]).And.NotContain(typeof(TenantId), "the tenant is a string (C6.1)");
        ids.Should().OnlyContain(type => type.IsValueType && type.Namespace == "PrismRag.SharedKernel.Ids");
    }
}

[Trait("Category", "Unit")]
public sealed class ConcurrencyTokenConventionTests
{
    [Fact]
    public void Convention__entity__maps_the_token_to_xmin()
    {
        using var context = TestDbContext.Offline();
        var token = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Widget))!.FindProperty(ConcurrencyToken.PropertyName)!;

        token.IsShadowProperty().Should().BeTrue();
        token.IsConcurrencyToken.Should().BeTrue();
        token.GetColumnName().Should().Be("xmin");
        token.GetColumnType().Should().Be("xid");
        token.ValueGenerated.Should().Be(ValueGenerated.OnAddOrUpdate);
    }

    [Fact]
    public void Convention__owned_document__has_no_token_of_its_own()
    {
        using var context = TestDbContext.Offline();
        var settings = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WidgetSettings))!;

        settings.FindProperty(ConcurrencyToken.PropertyName).Should().BeNull();
    }

    [Fact]
    public void Of__entity_of_a_type_without_a_token__is_null()
    {
        using var context = TestDbContext.Offline();
        var settings = new WidgetSettings();
        var widget = new Widget(WidgetId.New(), "w") { Settings = settings };
        context.Widgets.Attach(widget);

        ConcurrencyToken.Of(context, widget).Should().Be(0u);
        ConcurrencyToken.Of(context, settings).Should().BeNull();
    }
}

[Trait("Category", "Unit")]
public sealed class JsonColumnConventionTests
{
    [Fact]
    public void Convention__document__is_a_snake_case_jsonb_column_with_snake_case_keys()
    {
        using var context = TestDbContext.Offline();
        var model = context.GetService<IDesignTimeModel>().Model;
        var settings = model.FindEntityType(typeof(WidgetSettings))!;
        var limits = model.FindEntityType(typeof(WidgetLimits))!;

        settings.GetContainerColumnName().Should().Be("settings");
        settings.FindProperty(nameof(WidgetSettings.SchemaVersion))!.GetJsonPropertyName().Should().Be("schema_version");
        settings.FindProperty(nameof(WidgetSettings.MaxItems))!.GetJsonPropertyName().Should().Be("max_items");
        settings.FindProperty(nameof(WidgetSettings.DisplayColour))!.GetJsonPropertyName().Should().Be("display_colour");
        limits.GetJsonPropertyName().Should().Be("limits");
        limits.FindProperty(nameof(WidgetLimits.HardCap))!.GetJsonPropertyName().Should().Be("hard_cap");
    }

    [Fact]
    public void OwnsJson__navigation_that_is_not_a_property__is_rejected()
    {
        var builder = new ModelBuilder();

        var act = () => builder.Entity<Widget>().OwnsJson(widget => widget.Settings ?? new WidgetSettings());

        act.Should().Throw<ArgumentException>().WithParameterName("navigation");
    }
}

[Trait("Category", "Unit")]
public sealed class ModuleBoundaryTests
{
    [Fact]
    public void Model__entity_of_another_assembly__is_refused()
    {
        using var context = TrespassingDbContext.Offline();

        var act = () => context.Model;

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*module 'test'*PrismRag.Infrastructure.Persistence.SchemaInfoRecord*another assembly*");
    }

    [Fact]
    public void Model__configuration_for_another_context__is_not_applied()
    {
        using var context = InfrastructureDbContextFactory.Offline();

        context.Model.FindEntityType(typeof(Widget)).Should().BeNull();
        context.Model.FindEntityType(typeof(SchemaInfoRecord))!.GetTableName().Should().Be("schema_info");
    }

    [Fact]
    public void HistoryTable__of_a_module_context__is_named_after_the_module()
    {
        PersistenceServiceCollectionExtensions.HistoryTableOf(typeof(TestDbContext)).Should().Be("__migrations_test");
        PersistenceServiceCollectionExtensions.HistoryTableOf(typeof(InfrastructureDbContext)).Should().Be("__migrations_infrastructure");
    }

    [Fact]
    public void HistoryTable__of_a_context_that_is_not_a_module__is_refused()
    {
        var act = () => PersistenceServiceCollectionExtensions.HistoryTableOf(typeof(DbContext));

        act.Should().Throw<ArgumentException>().WithMessage("*not the context of a module*");
    }
}

internal static class InfrastructureDbContextFactory
{
    public static InfrastructureDbContext Offline() =>
        new((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>()
            .UsePrismRagPostgres<InfrastructureDbContext>("Host=localhost;Database=never_opened")
            .Options);
}

[Trait("Category", "Unit")]
public sealed class NamingTests
{
    [Theory]
    [InlineData("CreatedAt", "created_at")]
    [InlineData("Id", "id")]
    [InlineData("HTTPServer", "http_server")]
    [InlineData("ParseHTML", "parse_html")]
    [InlineData("Version2Name", "version2_name")]
    [InlineData("already_snake", "already_snake")]
    [InlineData("x", "x")]
    public void SnakeCase__name__is_rewritten_like_columns(string name, string expected) => SnakeCase.Of(name).Should().Be(expected);

    [Theory]
    [InlineData("schema_info")]
    [InlineData("_private")]
    [InlineData("t1")]
    public void SqlIdentifier__plain_identifier__is_accepted(string name) => SqlIdentifier.Require(name, nameof(name)).Should().Be(name);

    [Theory]
    [InlineData("Schema")]
    [InlineData("1table")]
    [InlineData("a-b")]
    [InlineData("a\"; DROP TABLE x; --")]
    [InlineData("")]
    public void SqlIdentifier__anything_else__is_refused(string name)
    {
        var act = () => SqlIdentifier.Require(name, nameof(name));

        act.Should().Throw<ArgumentException>().WithParameterName(nameof(name));
    }

    [Fact]
    public void SqlIdentifier__longer_than_63__is_refused()
    {
        var act = () => SqlIdentifier.Require(new string('a', 64), "name");

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MigrationsHistory__module__names_its_table() => MigrationsHistory.TableFor("identity").Should().Be("__migrations_identity");
}

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Npgsql;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Plugins.Search.Postgres.Tests;

[Trait("Category", "Unit")]
public sealed class SearchPostgresPluginTests
{
    [Fact]
    public void Manifest__names_the_port_and_the_options()
    {
        var manifest = new SearchPostgresPlugin().Manifest;

        manifest.Id.Should().Be("search.postgres");
        manifest.Implements.Should().Equal(PortId.SearchIndex);
        manifest.OptionsType.Should().Be<PostgresSearchOptions>();
        manifest.License.Should().Be("Apache-2.0");
    }

    [Fact]
    public void Host__selecting_postgres__serves_the_search_index_from_the_plugin_with_its_health_check()
    {
        var services = new ServiceCollection();
        services.AddLogging();

        services.AddPrismRagPlugins(Settings(("PrismRag:Plugins:Catalogue:search.postgres:ConnectionString", "Host=localhost;Database=never_opened")), new Environment(), Catalog());
        using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<PortResolver<ISearchIndexProvider>>().Resolve();
        store.Should().BeOfType<PostgresSearchIndexProvider>();
        store.Key.Should().Be("postgres");
        store.Capabilities.Should().Be(PostgresSearchIndexProvider.AllCapabilities);
        provider.GetService<SearchDatabaseHealthCheck>().Should().NotBeNull();
    }

    [Fact]
    public void Host__without_a_connection_string__refuses_to_start_naming_the_setting()
    {
        var act = () => new ServiceCollection().AddPrismRagPlugins(Settings(), new Environment(), Catalog());

        act.Should().Throw<PluginLoadException>().WithMessage("*ConnectionString*");
    }

    [Fact]
    public void A_role_that_is_no_plain_identifier__is_refused()
    {
        var act = () => new SearchDatabase(new PostgresSearchOptions { ConnectionString = "Host=localhost", ApplicationRole = "app; DROP ROLE x" });

        act.Should().Throw<ArgumentException>().WithMessage("*plain lower-case identifier*");
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UndefinedTable, typeof(CollectionNotFoundException))]
    [InlineData(PostgresErrorCodes.QueryCanceled, typeof(TransientPortException))]
    [InlineData(PostgresErrorCodes.DeadlockDetected, typeof(TransientPortException))]
    [InlineData(PostgresErrorCodes.InvalidParameterValue, typeof(PermanentPortException))]
    [InlineData(PostgresErrorCodes.AdminShutdown, typeof(TransientPortException))]
    public void Database_errors__become_the_ports_exceptions(string state, Type expected)
    {
        var error = new PostgresException("said no", "ERROR", "ERROR", state);

        var translated = SearchDatabase.Translate(error);

        translated.Should().BeOfType(expected);
        translated.InnerException.Should().BeSameAs(error);
    }

    private static PluginCatalog Catalog() => PluginCatalog.FromAssemblies(typeof(SearchPostgresPlugin).Assembly);

    private static IConfiguration Settings(params (string Key, string? Value)[] more)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PrismRag:Plugins:Load:Enabled:0"] = SearchPostgresPlugin.PluginId,
            ["PrismRag:Plugins:SearchIndex:Provider"] = SearchPostgresPlugin.ProviderKey,
        };
        foreach (var (key, value) in more)
        {
            values[key] = value;
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private sealed class Environment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "PrismRag.Plugins.Search.Postgres.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

[Trait("Category", "Unit")]
public sealed class FieldCodecTests
{
    private static readonly CollectionSchema _schema = new(CollectionName.Chunks(4),
    [
        FieldSpec.Keyword(IndexFields.Tags, isArray: true),
        FieldSpec.Integer(IndexFields.Pages, isArray: true),
        FieldSpec.Float(IndexFields.Priority),
        FieldSpec.DateTime(IndexFields.UpdatedAt),
        FieldSpec.Json(IndexFields.Metadata),
        FieldSpec.Text(IndexFields.Questions, isArray: true),
    ]);

    [Fact]
    public void Fields__survive_the_round_trip_with_their_types()
    {
        var instant = new DateTimeOffset(2026, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)).AddTicks(1234);
        var fields = new Dictionary<string, object?>
        {
            [IndexFields.Tags] = new[] { "a", "b" },
            [IndexFields.Pages] = new[] { 4, 5 },
            [IndexFields.Priority] = 1.0,
            [IndexFields.UpdatedAt] = instant,
            [IndexFields.Metadata] = new Dictionary<string, object?> { ["author"] = "ada", ["year"] = 1843, ["scores"] = new[] { 1.5, 2.5 }, ["nested"] = new Dictionary<string, object?> { ["ok"] = true } },
            [IndexFields.Questions] = new List<string> { "why?" },
            ["unknown_number"] = 2.5,
            ["unknown_text"] = "x",
            ["unknown_null"] = null,
            ["when"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified),
            ["large"] = ulong.MaxValue,
            ["decimal"] = 1.25m,
            ["map"] = new System.Collections.Hashtable { ["k"] = "v" },
            ["element"] = JsonDocument.Parse("{\"x\":1}").RootElement,
            ["other"] = Guid.Empty,
            [IndexFields.Id] = "skipped",
        };

        var read = FieldCodec.Decode(FieldCodec.Encode(fields), _schema, FieldSelection.Default);

        read.Should().NotContainKey(IndexFields.Id, "the id is a column");
        read[IndexFields.Tags].Should().BeEquivalentTo(new[] { "a", "b" });
        read[IndexFields.Pages].Should().BeEquivalentTo(new[] { 4L, 5L });
        read[IndexFields.Priority].Should().Be(1.0);
        read[IndexFields.UpdatedAt].Should().Be(instant);
        var metadata = read[IndexFields.Metadata].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>().Subject;
        metadata["author"].Should().Be("ada");
        metadata["year"].Should().Be(1843L);
        metadata["scores"].Should().BeEquivalentTo(new object[] { 1.5, 2.5 });
        read[IndexFields.Questions].Should().BeEquivalentTo(new[] { "why?" });
        read["unknown_number"].Should().Be(2.5);
        read["unknown_null"].Should().BeNull();
        read["when"].Should().Be("2026-01-01T00:00:00.0000000Z");
        read["map"].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>();
        read["other"].Should().Be(Guid.Empty.ToString());
        FieldCodec.Decode(FieldCodec.Encode(fields), _schema, FieldSelection.Only(IndexFields.Tags)).Keys.Should().Equal(IndexFields.Tags);
    }

    [Fact]
    public void A_number_json_cannot_hold__is_refused()
    {
        var act = () => FieldCodec.Encode(new Dictionary<string, object?> { ["x"] = double.NaN });

        act.Should().Throw<PermanentPortException>();
    }

    [Fact]
    public void Facet_values__take_the_type_of_their_field()
    {
        static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

        FieldCodec.ToFilterValue(Json("\"2026-01-01T00:00:00.0000000Z\""), FieldSpec.DateTime(IndexFields.UpdatedAt)).Should().Be((FilterValue)new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        FieldCodec.ToFilterValue(Json("2"), FieldSpec.Float(IndexFields.Priority)).Should().Be((FilterValue)2.0);
        FieldCodec.ToFilterValue(Json("2"), null).Should().Be((FilterValue)2L);
        FieldCodec.ToFilterValue(Json("2.5"), null).Should().Be((FilterValue)2.5);
        FieldCodec.ToFilterValue(Json("true"), null).Should().Be((FilterValue)true);
        FieldCodec.ToFilterValue(Json("false"), null).Should().Be((FilterValue)false);
        FieldCodec.ToFilterValue(Json("[1]"), null).Should().BeNull();
    }

    [Fact]
    public void A_collection_description__reads_back_as_the_same_fields()
    {
        FieldSpec[] fields =
        [
            FieldSpec.Keyword("k", isArray: true), FieldSpec.Text("t", "de"), FieldSpec.Integer("i"), FieldSpec.Float("f"), FieldSpec.Boolean("b"),
            FieldSpec.DateTime("d"), FieldSpec.DenseVector("vector", 3, VectorMetric.DotProduct), FieldSpec.SparseVector("s"), FieldSpec.Json("j"),
        ];

        var schema = CollectionSchema.Read(CollectionName.Chunks(3), CollectionSchema.Describe(fields));

        schema.Fields.Should().Equal(fields);
        schema.Vector!.Metric.Should().Be(VectorMetric.DotProduct);
        CollectionSchema.Read(CollectionName.Chunks(3), CollectionSchema.Describe([FieldSpec.DenseVector("vector", 3, VectorMetric.Euclidean)])).Vector!.Metric.Should().Be(VectorMetric.Euclidean);
        schema.Table.Should().Be("\"chunks_d3\"");
    }

    [Theory]
    [InlineData("en", "english")]
    [InlineData("pt-BR", "portuguese")]
    [InlineData("DE", "german")]
    [InlineData("ja", "simple")]
    [InlineData("", "simple")]
    [InlineData(null, "simple")]
    public void A_language__has_its_configuration_or_the_simple_one(string? language, string configuration) =>
        TextSearchConfigResolver.Resolve(language).Should().Be(configuration);
}

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Templates.Tests;

/// <summary>An API host with the text parsers, the built-in chunkers, enrichers and compilers loaded.</summary>
public sealed class CatalogueHost : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();

    public ApiTestHost Host { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        Host = await ApiTestHost.StartAsync(_server, new ApiTestHostOptions
        {
            Plugins =
            [
                typeof(Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(Plugins.Chunking.ChunkingPlugin).Assembly,
                typeof(Plugins.Enrichment.EnrichmentPlugin).Assembly, typeof(Plugins.Compilation.CompilationPlugin).Assembly,
            ],
            Settings = new Dictionary<string, string?>
            {
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:3"] = "enrichment.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:4"] = "compilation.builtin",
            },
        }, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _server.DisposeAsync();
    }
}

/// <summary>
/// The catalogue routes (C4.3): the lists equal the loaded plugins, every options schema is an object schema, and one
/// that requires nothing accepts empty options (DescriptorSchemaTests, for the plugins the host loads), the kinds' schemas and the built-in
/// templates are listed, and the entity tag lets a client keep its copy.
/// </summary>
[Trait("Category", "Component")]
public sealed class CatalogueRoutesTests(CatalogueHost fixture) : IClassFixture<CatalogueHost>
{
    [Fact]
    public async Task The_lists__equal_the_loaded_plugins__and_each_options_schema_is_an_object_schema()
    {
        using var client = NewClient();
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;

        foreach (var (route, expected) in new (string, IEnumerable<string>)[]
        {
            ("chunkers", services.GetServices<IChunker>().Select(c => c.Descriptor.Id)),
            ("enrichers", services.GetServices<IChunkEnricher>().Select(e => e.Descriptor.Id)),
            ("compilers", services.GetServices<IKnowledgeCompiler>().Select(c => c.Descriptor.Id)),
            ("parsers", services.GetServices<IDocumentParser>().Select(p => p.Descriptor.Id)),
        })
        {
            var (status, list) = await Templates.SendAsync(client, HttpMethod.Get, $"api/v1/catalog/{route}");

            status.Should().Be(HttpStatusCode.OK, route);
            list.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().BeEquivalentTo(expected, route);
            expected.Should().NotBeEmpty(route);
            foreach (var item in list.EnumerateArray())
            {
                var schema = item.GetProperty("optionsSchema");
                schema.GetProperty("type").GetString().Should().Be("object", $"{route}/{item.GetProperty("id")}");
                if (!schema.TryGetProperty("required", out _))
                {
                    JsonSchemaChecker.Check(schema, JsonElement.Parse("{}")).Should().BeEmpty($"{route}/{item.GetProperty("id")} declares no required option, so it runs with none");
                }
            }
        }
    }

    [Fact]
    public async Task The_template_kinds__and_the_capabilities__are_listed()
    {
        using var client = NewClient();

        var (kindsStatus, kinds) = await Templates.SendAsync(client, HttpMethod.Get, "api/v1/catalog/templates");
        var (capabilitiesStatus, capabilities) = await Templates.SendAsync(client, HttpMethod.Get, "api/v1/catalog/capabilities");

        kindsStatus.Should().Be(HttpStatusCode.OK);
        kinds.GetProperty("formatVersion").GetString().Should().Be("prism.rag/1.0");
        kinds.GetProperty("kinds").EnumerateArray().Select(kind => kind.GetProperty("kind").GetString()).Should().Equal("ingestion", "extraction", "compilation", "retrieval", "ontology", "profile");
        kinds.GetProperty("kinds").EnumerateArray().Should().OnlyContain(kind => kind.GetProperty("schema").GetProperty("type").GetString() == "object");
        kinds.GetProperty("builtIn").EnumerateArray().Select(template => template.GetProperty("name").GetString()).Should().Contain(["builtin/hybrid", "builtin/general"]);
        capabilitiesStatus.Should().Be(HttpStatusCode.OK);
        var strategies = capabilities.GetProperty("strategies").EnumerateArray().ToList();
        strategies.Select(strategy => strategy.GetProperty("id").GetString()).Should().Contain(["hybrid", "corrective", "graph", "agentic", "sql"]);
        strategies.Single(strategy => strategy.GetProperty("id").GetString() == "hybrid").GetProperty("unavailable").ValueKind.Should().Be(JsonValueKind.Null, "hybrid is built in");
        strategies.Single(strategy => strategy.GetProperty("id").GetString() == "graph").GetProperty("unavailable").GetString().Should().Contain("C5.5");
        var (strategiesStatus, listed) = await Templates.SendAsync(client, HttpMethod.Get, "api/v1/catalog/strategies");
        strategiesStatus.Should().Be(HttpStatusCode.OK);
        listed.EnumerateArray().Select(strategy => strategy.GetProperty("id").GetString()).Should().Equal(strategies.Select(strategy => strategy.GetProperty("id").GetString()));
        capabilities.GetProperty("host").GetProperty("skillScripts").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task The_entity_tag__lets_a_client_keep_its_copy()
    {
        using var client = NewClient();
        using var first = await client.Http.GetAsync(new Uri("api/v1/catalog/chunkers", UriKind.Relative), Templates.Cancellation);
        var tag = first.Headers.ETag;

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("api/v1/catalog/chunkers", UriKind.Relative));
        request.Headers.IfNoneMatch.Add(tag!);
        using var second = await client.Http.SendAsync(request, Templates.Cancellation);
        using var other = await client.Http.GetAsync(new Uri("api/v1/catalog/compilers", UriKind.Relative), Templates.Cancellation);

        tag.Should().NotBeNull();
        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
        other.Headers.ETag.Should().Be(tag, "one tag covers everything loaded, so it changes when the set does");
    }

    [Fact]
    public async Task A_document_is_validated_without_being_saved()
    {
        using var client = NewClient();

        var (status, report) = await Templates.SendAsync(client, HttpMethod.Post, "api/v1/templates:validate", new
        {
            document = new
            {
                template = "prism.rag/1.0",
                kind = "ingestion",
                stages = new { parse = new { parser = "auto" }, chunk = new { chunker = "not-loaded" }, embed = new { fields = new[] { "text" } }, index = new { batchSize = 64 } },
            },
        });
        var (_, valid) = await Templates.SendAsync(client, HttpMethod.Post, "api/v1/templates:validate", new
        {
            document = new { template = "prism.rag/1.0", kind = "retrieval", strategy = "hybrid" },
            stage = "draft",
        });

        status.Should().Be(HttpStatusCode.OK);
        report.GetProperty("findings").EnumerateArray().Should().Contain(finding => finding.GetProperty("code").GetString() == "TPL-301" && finding.GetProperty("pointer").GetString() == "/stages/chunk/chunker");
        report.GetProperty("identity").ValueKind.Should().Be(JsonValueKind.Null);
        valid.GetProperty("findings").GetArrayLength().Should().Be(0);
        valid.GetProperty("identity").GetString().Should().StartWith("sha256:");
    }

    private PrismRag.Client.PrismRagClient NewClient()
    {
        var user = fixture.Host.Identities.Register($"reader-{IdFactory.System.NewGuid():N}@example.com");
        var client = PrismRag.Client.PrismRagClient.Create(new PrismRag.Client.PrismRagClientOptions { BaseAddress = fixture.Host.Address, Transport = fixture.Host.Identities.Handler(user, fixture.Host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = user.PersonalTenant;
        return client;
    }
}

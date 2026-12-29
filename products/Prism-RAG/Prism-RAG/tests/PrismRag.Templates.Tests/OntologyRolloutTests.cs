using System.Net;
using System.Text.Json;
using PrismRag.Templates.Application;

namespace PrismRag.Templates.Tests;

/// <summary>
/// An ontology's roll-out (design 04, section 11): a new version changes nothing pinned until it is rolled out, which
/// publishes again the templates that pin an older version, round by round, and pins the datasets that use them again.
/// </summary>
[Trait("Category", "Component")]
public sealed class OntologyRolloutTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    private static object Ontology(string name, params string[] types) => new
    {
        template = "prism.rag/1.0",
        kind = "ontology",
        name,
        extends = "builtin/general@1",
        entityTypes = types.Select(type => new { name = type, description = $"{type}: a part of the supply chain" }).ToArray(),
    };

    [Fact]
    public async Task A_new_version__is_rolled_out_through_compilation_and_ingestion__and_the_datasets_are_pinned_to_it__after_a_dry_run_that_writes_nothing()
    {
        using var owner = fixture.NewTenant(out _);
        var ontology = Templates.Name("suppliers");
        var compilation = Templates.Name("supplier-graph");
        var ingestion = Templates.Name("supplier-docs");
        await Templates.PublishAsync(owner, ontology, Ontology(ontology, "Supplier"), "ontology");
        await Templates.PublishAsync(owner, compilation, new
        {
            template = "prism.rag/1.0",
            kind = "compilation",
            name = compilation,
            compilers = new[] { new { compiler = "compilation.graph", scope = "dataset", extraction = "builtin/entities-and-relations@1", ontology } },
        }, "compilation");
        await Templates.PublishAsync(owner, ingestion, new { template = "prism.rag/1.0", kind = "ingestion", name = ingestion, extends = "builtin/general@1", stages = new { compile = compilation } }, "ingestion");
        var (created, dataset) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = Templates.Name("suppliers"), templates = new[] { $"{ingestion}@1" } });
        created.Should().Be(HttpStatusCode.Created, dataset.ToString());
        var id = dataset.GetProperty("id").GetString()!;
        var second = await Templates.PublishAsync(owner, ontology, Ontology(ontology, "Supplier", "Shipment"), "ontology");

        var (dryStatus, dry) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/templates/ontology/{ontology}:roll-out", new { dryRun = true });
        var (_, untouched) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/compilation/{compilation}");
        var (status, rolled) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/templates/ontology/{ontology}:roll-out", new { });
        var (_, compiled) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/templates/compilation/{compilation}/versions/2");
        var (_, pins) = await Templates.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{id}/templates");
        var (_, again) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/templates/ontology/{ontology}:roll-out", new { });

        dryStatus.Should().Be(HttpStatusCode.OK, dry.ToString());
        dry.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        dry.GetProperty("templates").EnumerateArray().Select(template => (template.GetProperty("kind").GetString(), template.GetProperty("name").GetString())).Should()
            .Equal(("compilation", compilation), ("ingestion", ingestion));
        dry.GetProperty("datasets").EnumerateArray().Single().GetProperty("datasetId").GetString().Should().Be(id);
        untouched.GetProperty("latestVersion").GetInt32().Should().Be(1, "a dry run publishes nothing");

        status.Should().Be(HttpStatusCode.OK, rolled.ToString());
        rolled.GetProperty("ontology").GetString().Should().Be($"{ontology}@2");
        rolled.GetProperty("templates").EnumerateArray().Select(template => template.GetProperty("toVersion").GetInt32()).Should().Equal(2, 2);
        compiled.GetProperty("document").ToString().Should().Contain($"{ontology}@{second.GetProperty("identity").GetString()}", "the compilation now builds under the new version of the ontology");
        var repinned = rolled.GetProperty("datasets").EnumerateArray().Single();
        repinned.GetProperty("problem").ValueKind.Should().Be(JsonValueKind.Null, repinned.ToString());
        repinned.GetProperty("affectedDocuments").GetInt32().Should().Be(0, "the dataset holds no documents yet");
        repinned.GetProperty("reapplyRequested").GetBoolean().Should().BeFalse("nothing changed for a document, so nothing is ingested again");
        pins.GetProperty("pins").EnumerateArray().Single().GetProperty("version").GetInt32().Should().Be(2, "the dataset pins the ingestion template's new version");
        again.GetProperty("templates").GetArrayLength().Should().Be(0, "once rolled out, nothing pins the old version any more");
    }

    [Fact]
    public async Task An_ontology_that_does_not_exist__is_not_found()
    {
        using var owner = fixture.NewTenant(out _);

        var (status, _) = await Templates.SendAsync(owner, HttpMethod.Post, $"api/v1/templates/ontology/{Templates.Name("nowhere")}:roll-out", new { dryRun = true });

        status.Should().Be(HttpStatusCode.NotFound);
    }
}

/// <summary>The rewrite of a template's source by a roll-out (<see cref="OntologyRollout.Rewrite"/>).</summary>
[Trait("Category", "Unit")]
public sealed class OntologyRolloutRewriteTests
{
    private static readonly Dictionary<string, OntologyRollout.Moved> _moved = new(StringComparer.Ordinal)
    {
        ["suppliers@sha256:old"] = new("ontology", "suppliers", "suppliers@2"),
    };

    [Fact]
    public void A_reference_the_source_writes__is_replaced_where_the_resolved_document_pins_it()
    {
        const string Source = """{"kind":"compilation","compilers":[{"compiler":"compilation.graph","ontology":"suppliers"}]}""";
        const string Resolved = """{"kind":"compilation","compilers":[{"compiler":"compilation.graph","ontology":"suppliers@sha256:old"}]}""";

        var rewritten = OntologyRollout.Rewrite("compilation", Source, Resolved, _moved);

        rewritten["compilers"]![0]!["ontology"]!.GetValue<string>().Should().Be("suppliers@2");
    }

    [Fact]
    public void A_reference_the_source_inherits_from_a_parent_left_as_it_is__is_written_into_the_source()
    {
        const string Source = """{"kind":"compilation","extends":"builtin/graph@1","quietPeriodSeconds":60}""";
        const string Resolved = """{"kind":"compilation","compilers":[{"compiler":"compilation.graph","ontology":"suppliers@sha256:old"}],"quietPeriodSeconds":60}""";

        var rewritten = OntologyRollout.Rewrite("compilation", Source, Resolved, _moved);

        rewritten["extends"]!.GetValue<string>().Should().Be("builtin/graph@1");
        rewritten["compilers"]![0]!["ontology"]!.GetValue<string>().Should().Be("suppliers@2", "the list it inherits is written in whole, with the new reference");
    }

    [Fact]
    public void A_template_whose_parent_is_rolled_out__names_the_parent_s_new_version__and_inherits_the_rest()
    {
        var moved = new Dictionary<string, OntologyRollout.Moved>(_moved, StringComparer.Ordinal) { ["base-graph@sha256:p1"] = new("compilation", "base-graph", "base-graph@3") };
        const string Source = """{"kind":"compilation","extends":"base-graph@2","quietPeriodSeconds":60}""";
        const string Resolved = """{"kind":"compilation","compilers":[{"compiler":"compilation.graph","ontology":"suppliers@sha256:old"}],"quietPeriodSeconds":60}""";

        var rewritten = OntologyRollout.Rewrite("compilation", Source, Resolved, moved);

        rewritten["extends"]!.GetValue<string>().Should().Be("base-graph@3");
        rewritten.ContainsKey("compilers").Should().BeFalse("the parent's new version carries the new reference");
    }
}

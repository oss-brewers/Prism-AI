using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;
using PrismRag.Templates.Extraction;

namespace PrismRag.Templates.Tests;

/// <summary>An ontology's classification of a graph extraction's result (C4.10, <c>OntologyMappingTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class OntologyMappingTests
{
    internal const string Ontology = """
        template: prism.rag/1.0
        kind: ontology
        name: supplier-contracts
        entityTypes:
          - name: Supplier
            aliases: [vendor, contractor]
          - name: Contract
            attributes:
              - { name: effectiveDate, type: date, normalise: dates.normalise@1 }
          - name: Person
        relationTypes:
          - { name: PARTY_TO, from: [Supplier], to: [Contract] }
          - { name: KNOWS, from: [Person], to: [Person], symmetric: true }
        """;

    private static OntologyModel Model(string rules = "") => OntologyModel.From(TemplateReader.Read(Ontology + "\n" + rules).Root);

    private static JsonObject Result() => JsonNode.Parse("""
        {"entities":[
          {"name":"Acme Ltd","type":"Supplier"},
          {"name":"Northwind","type":"vendor"},
          {"name":"Master agreement","type":"Contract","attributes":{"effectiveDate":"1 March 2026"}},
          {"name":"Mars","type":"Planet"}],
         "relations":[
          {"source":"Acme Ltd","target":"Master agreement","type":"PARTY_TO"},
          {"source":"Master agreement","target":"Acme Ltd","type":"PARTY_TO"},
          {"source":"Acme Ltd","target":"Mars","type":"PARTY_TO"},
          {"source":"Northwind","target":"Master agreement","type":"party to"}]}
        """)!.AsObject();

    private static Task<JsonNode?> Normalise(string reference, JsonNode? value) =>
        Task.FromResult<JsonNode?>(new JsonObject { ["value"] = new JsonObject { ["from"] = "2026-03-01", ["to"] = "2026-03-01", ["granularity"] = "day", ["by"] = reference } });

    [Fact]
    public async Task Types_map_by_name_and_alias__unknown_ones_drop__and_relations_keep_to_the_ends_they_allow()
    {
        var result = Result();

        var outcome = await OntologyClassification.ApplyAsync(Model(), result, Normalise, TestContext.Current.CancellationToken);

        result["entities"]!.AsArray().Select(entity => (entity!["name"]!.GetValue<string>(), entity["type"]!.GetValue<string>()))
            .Should().Equal(("Acme Ltd", "Supplier"), ("Northwind", "Supplier"), ("Master agreement", "Contract"));
        result["relations"]!.AsArray().Select(relation => (relation!["source"]!.GetValue<string>(), relation["type"]!.GetValue<string>()))
            .Should().Equal(("Acme Ltd", "PARTY_TO"), ("Northwind", "PARTY_TO"));
        (outcome.Mapped, outcome.Dropped, outcome.Failure).Should().Be((2, 3, (string?)null), "vendor and 'party to' were mapped; Mars, the reversed relation and the one to Mars dropped");
        outcome.Warnings.Should().OnlyContain(warning => warning.Code == OntologyClassification.DroppedWarning);
    }

    [Fact]
    public async Task An_attribute_the_ontology_normalises__goes_through_its_function()
    {
        var result = Result();

        await OntologyClassification.ApplyAsync(Model(), result, Normalise, TestContext.Current.CancellationToken);

        var contract = result["entities"]!.AsArray().Single(entity => entity!["name"]!.GetValue<string>() == "Master agreement")!;
        contract["attributes"]!["effectiveDate"]!["from"]!.GetValue<string>().Should().Be("2026-03-01");
        contract["attributes"]!["effectiveDate"]!["by"]!.GetValue<string>().Should().Be("dates.normalise@1");
    }

    [Fact]
    public async Task Under_keep_as_other__an_unknown_type_is_kept__and_under_fail__it_fails()
    {
        var kept = Result();
        var keeping = await OntologyClassification.ApplyAsync(Model("rules: { unknownEntityType: keep-as-other }\n"), kept, Normalise, TestContext.Current.CancellationToken);
        var failing = await OntologyClassification.ApplyAsync(Model("rules: { unknownEntityType: fail }\n"), Result(), Normalise, TestContext.Current.CancellationToken);

        kept["entities"]!.AsArray().Should().Contain(entity => entity!["name"]!.GetValue<string>() == "Mars" && entity["type"]!.GetValue<string>() == OntologyModel.OtherType);
        keeping.Failure.Should().BeNull();
        failing.Failure.Should().Contain("Planet");
    }

    [Fact]
    public async Task The_runner__gives_the_model_the_type_block__narrows_the_schema__and_classifies_what_it_answers()
    {
        var chat = new ScriptedChat(_ => ScriptedChat.Text(Result().ToJsonString()));
        var runner = new RunnerRig
        {
            Chat = chat,
            OntologyYaml = Ontology,
            TemplateJson = """{"template":"prism.rag/1.0","kind":"extraction","scope":"document","instructions":"Extract the parties.","ontology":"supplier-contracts@1","output":{"target":"graph","schema":{"type":"object","properties":{"entities":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"type":{"type":"string"}}}},"relations":{"type":"array","items":{"type":"object","properties":{"source":{"type":"string"},"target":{"type":"string"},"type":{"type":"string"}}}}}}}}""",
        }.Build();

        var outcome = await runner.ExtractAsync(new ExtractionRequest("graph@1", RunnerRig.Sources(2)), TestContext.Current.CancellationToken);

        outcome.IsSuccess.Should().BeTrue(outcome.IsFailure ? outcome.Error.Message : null);
        (outcome.Value.OntologyMapped, outcome.Value.OntologyDropped).Should().Be((2, 3));
        var graph = outcome.Value.Items.Single().Value;
        graph["entities"]!.AsArray().Select(entity => entity!["type"]!.GetValue<string>()).Should().OnlyContain(type => type == "Supplier" || type == "Contract");
        var (messages, options) = chat.Calls.Single();
        string.Join("\n", messages.Select(message => message.Text)).Should().Contain("Use only these entity types:").And.Contain("- Supplier");
        var schema = ((ChatResponseFormatJson)options!.ResponseFormat!).Schema!.Value;
        schema.GetProperty("properties").GetProperty("entities").GetProperty("items").GetProperty("properties").GetProperty("type").GetProperty("enum")
            .EnumerateArray().Select(name => name.GetString()).Should().Equal("Supplier", "Contract", "Person");
    }
}

/// <summary>An ontology's identity in what names it, and the ontologies' catalogue (C4.10, <c>OntologyIdentityTests</c>).</summary>
[Trait("Category", "Component")]
public sealed class OntologyIdentityTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    private static object Ontology(string extraType) => new Dictionary<string, object?>
    {
        ["template"] = "prism.rag/1.0",
        ["kind"] = "ontology",
        ["entityTypes"] = new object[] { new { name = "Supplier" }, new { name = "Contract" }, new { name = extraType } },
        ["relationTypes"] = new object[] { new { name = "PARTY_TO", from = new[] { "Supplier" }, to = new[] { "Contract" } } },
    };

    // A graph extraction that names the ontology: its reference is pinned by identity on publishing, as a compilation's is.
    private static object Extraction(string ontology) => new Dictionary<string, object?>
    {
        ["template"] = "prism.rag/1.0",
        ["kind"] = "extraction",
        ["scope"] = "document",
        ["instructions"] = "Extract the parties and their contracts.",
        ["ontology"] = ontology,
        ["output"] = new
        {
            target = "graph",
            schema = new
            {
                type = "object",
                properties = new
                {
                    entities = new { type = "array", items = new { type = "object", properties = new { name = new { type = "string" }, type = new { type = "string" } } } },
                    relations = new { type = "array", items = new { type = "object", properties = new { source = new { type = "string" }, target = new { type = "string" }, type = new { type = "string" } } } },
                },
            },
        },
    };

    [Fact]
    public async Task A_changed_ontology__changes_the_identity_of_a_template_that_names_it__and_an_unchanged_one_does_not()
    {
        using var author = fixture.NewTenant(out _);
        var ontology = Templates.Name("domain");
        var extraction = Templates.Name("graph");
        await Templates.PublishAsync(author, ontology, Ontology("Person"), "ontology");

        var first = await Templates.PublishAsync(author, extraction, Extraction(ontology), "extraction");
        var again = await Templates.PublishAsync(author, extraction, Extraction(ontology), "extraction");
        await Templates.PublishAsync(author, ontology, Ontology("Product"), "ontology");
        var changed = await Templates.PublishAsync(author, extraction, Extraction(ontology), "extraction");

        again.GetProperty("identity").GetString().Should().Be(first.GetProperty("identity").GetString());
        again.GetProperty("unchanged").GetBoolean().Should().BeTrue();
        changed.GetProperty("identity").GetString().Should().NotBe(first.GetProperty("identity").GetString(), "the reference resolves to the ontology's new version");
    }

    [Fact]
    public async Task The_catalogue__lists_the_built_in_ontologies_and_the_tenant_s_with_their_types()
    {
        using var author = fixture.NewTenant(out _);
        var ontology = Templates.Name("listed");
        await Templates.PublishAsync(author, ontology, Ontology("Person"), "ontology");

        var (status, list) = await Templates.SendAsync(author, HttpMethod.Get, "api/v1/catalog/ontologies");

        status.Should().Be(HttpStatusCode.OK);
        var items = list.EnumerateArray().ToList();
        items.Select(item => item.GetProperty("reference").GetString()).Should().Contain(["builtin/general@1", "builtin/legal@1", "builtin/organisation@1", "builtin/biomedical@1", ontology + "@1"]);
        var mine = items.Single(item => item.GetProperty("reference").GetString() == ontology + "@1");
        mine.GetProperty("builtIn").GetBoolean().Should().BeFalse();
        mine.GetProperty("entityTypes").EnumerateArray().Select(type => type.GetProperty("name").GetString()).Should().Equal("Supplier", "Contract", "Person");
        mine.GetProperty("relationTypes")[0].GetProperty("from").EnumerateArray().Single().GetString().Should().Be("Supplier");
    }
}

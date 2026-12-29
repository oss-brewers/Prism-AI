using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Tests;

/// <summary>Domain ontologies (RAG-ONT-1 to RAG-ONT-5; C4.10's model).</summary>
[Trait("Category", "Unit")]
public sealed class OntologyModelTests
{
    private const string SupplierOntology = """
        template: prism.rag/1.0
        kind: ontology
        name: supplier-contracts
        entityTypes:
          - name: Supplier
            description: A company that supplies goods or services under a contract
            aliases: [vendor, contractor]
            examples: [Acme Ltd]
            attributes:
              - { name: registrationNumber, type: string }
          - name: Contract
            attributes:
              - { name: effectiveDate, type: date, normalise: dates.normalise@1 }
          - name: Person
        relationTypes:
          - { name: PARTY_TO, from: [Supplier], to: [Contract] }
          - { name: SUPERSEDES, from: [Contract], to: [Contract] }
          - { name: KNOWS, from: [Person], to: [Person], symmetric: true }
        """;

    private static OntologyModel Model(string yaml = SupplierOntology) => OntologyModel.From(TemplateReader.Read(yaml).Root);

    [Theory]
    [InlineData("Supplier", OntologyMatchKind.Exact, "Supplier")]
    [InlineData("supplier", OntologyMatchKind.Alias, "Supplier")]
    [InlineData("Vendor", OntologyMatchKind.Alias, "Supplier")]
    [InlineData("contractor ", OntologyMatchKind.Alias, "Supplier")]
    [InlineData("Planet", OntologyMatchKind.Dropped, null)]
    [InlineData(null, OntologyMatchKind.Dropped, null)]
    public void Entity_types__map_by_name_then_alias__and_unknown_ones_drop(string? given, OntologyMatchKind kind, string? type)
    {
        var match = Model().ClassifyEntity(given);

        Assert.Equal(kind, match.Kind);
        Assert.Equal(type, match.Type);
    }

    [Fact]
    public void Under_keep_as_other__an_unknown_type_is_kept_as_other()
    {
        var model = Model(SupplierOntology + "\nrules: { unknownEntityType: keep-as-other }\n");

        Assert.Equal(new OntologyMatch(OntologyMatchKind.Other, "Other"), model.ClassifyEntity("Planet"));
    }

    [Fact]
    public void A_relation__is_kept_only_between_the_types_it_allows__both_ways_when_symmetric()
    {
        var model = Model();

        Assert.True(model.ClassifyRelation("PARTY_TO", "Supplier", "Contract").IsKept);
        Assert.False(model.ClassifyRelation("PARTY_TO", "Contract", "Supplier").IsKept);
        Assert.True(model.ClassifyRelation("KNOWS", "Person", "Person").IsKept);
        Assert.Equal(new OntologyMatch(OntologyMatchKind.Alias, "PARTY_TO"), model.ClassifyRelation("party to", "Supplier", "Contract"));
        Assert.Equal(OntologyMatchKind.Dropped, model.ClassifyRelation("OWNS", "Supplier", "Contract").Kind);
    }

    [Fact]
    public void The_prompt_block__lists_types_examples_attributes_and_relations()
    {
        var block = Model().PromptBlock();

        Assert.Contains("- Supplier: A company that supplies goods or services under a contract", block, StringComparison.Ordinal);
        Assert.Contains("Examples: Acme Ltd", block, StringComparison.Ordinal);
        Assert.Contains("Attribute effectiveDate (date)", block, StringComparison.Ordinal);
        Assert.Contains("- PARTY_TO (Supplier -> Contract)", block, StringComparison.Ordinal);
        Assert.Contains("- KNOWS (Person -> Person), both ways", block, StringComparison.Ordinal);
        Assert.Equal(block, Model().PromptBlock());
    }

    [Fact]
    public void The_graph_schema__is_narrowed_to_the_declared_types()
    {
        var schema = (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"entities":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"type":{"type":"string"}}}},"relations":{"type":"array","items":{"type":"object","properties":{"type":{"type":"string"}}}}}}""")!;

        var narrowed = Model().NarrowGraphSchema(schema);

        Assert.Equal("""["Supplier","Contract","Person"]""", narrowed["properties"]!["entities"]!["items"]!["properties"]!["type"]!["enum"]!.ToJsonString());
        Assert.Equal("""["PARTY_TO","SUPERSEDES","KNOWS"]""", narrowed["properties"]!["relations"]!["items"]!["properties"]!["type"]!["enum"]!.ToJsonString());
        Assert.Null(schema["properties"]!["entities"]!["items"]!["properties"]!["type"]!["enum"]);
    }

    [Fact]
    public void A_valid_ontology__has_no_finding()
    {
        Assert.Empty(Model().Findings);
    }

    [Fact]
    public void TPL_641__duplicate_names_and_undeclared_ends__are_found()
    {
        var model = Model("""
            template: prism.rag/1.0
            kind: ontology
            entityTypes:
              - { name: Supplier, aliases: [vendor] }
              - { name: Vendor }
            relationTypes:
              - { name: OWNS, from: [Supplier], to: [Asset] }
            """);

        Assert.Contains(model.Findings, f => f.Code == "TPL-641" && f.Pointer == "/entityTypes/1");
        Assert.Contains(model.Findings, f => f.Code == "TPL-641" && f.Pointer == "/relationTypes/0/to/0");
    }

    [Fact]
    public void TPL_642__an_attribute_of_an_unknown_type__is_found()
    {
        var model = Model("template: prism.rag/1.0\nkind: ontology\nentityTypes:\n  - { name: Supplier, attributes: [ { name: size, type: colour } ] }\n");

        Assert.Contains(model.Findings, f => f.Code == "TPL-642" && f.Pointer == "/entityTypes/0/attributes/0/type");
    }
}

/// <summary>RAG profiles (RAG-PRF-1 to RAG-PRF-5; C5.10's model).</summary>
[Trait("Category", "Unit")]
public sealed class ProfileModelTests
{
    private const string GraphProfile = """
        template: prism.rag/1.0
        kind: profile
        name: builtin/graph
        architecture: graph
        summary: GraphRAG
        requires: [Graph, Communities]
        parameters:
          type: object
          properties:
            ontology:  { type: string, default: builtin/general@1, x-prism-ref: ontology }
            chatModel: { type: string, x-prism-ref: model }
            graphMode: { enum: [local, global, mixed], default: mixed }
            topK:      { type: integer, minimum: 1, maximum: 100, default: 8 }
        ingestion: [builtin/general@1]
        ontology: "{{ontology}}"
        extraction: [builtin/entities-and-relations@1]
        compilation: builtin/graph@1
        retrieval: builtin/graph@1
        bindings:
          chatModel: [ "retrieval:/answer/model", "extraction:/model" ]
          graphMode: [ "retrieval:/graph/mode" ]
          topK: [ "retrieval:/settings/topK" ]
        """;

    private static ProfileModel Model(string yaml = GraphProfile) => ProfileModel.From(TemplateReader.Read(yaml).Root);

    [Fact]
    public void A_valid_profile__has_no_finding__and_reads_its_parts()
    {
        var model = Model();

        Assert.Empty(model.Validate());
        Assert.Equal("graph", model.Architecture);
        Assert.Equal(["Graph", "Communities"], model.Requires);
        Assert.Equal(["ontology", "chatModel", "graphMode", "topK"], model.ParameterNames);
    }

    [Fact]
    public void The_defaults__write_nothing__and_substitute_the_placeholders()
    {
        var plan = Model().Plan(null);

        Assert.True(plan.IsValid);
        Assert.All(plan.Templates, t => Assert.False(t.NeedsOverride));
        Assert.Equal("builtin/general@1", plan.Templates.Single(t => t.Kind == TemplateKind.Ontology).Reference);
        Assert.Equal(["builtin/general@1"], plan.Ingestion.Select(t => t.Reference));
    }

    [Fact]
    public void A_changed_parameter__writes_its_bindings_into_the_templates_it_names()
    {
        var plan = Model().Plan(new JsonObject { ["chatModel"] = "route:analysts", ["graphMode"] = "local", ["ontology"] = "supplier-contracts@2" });

        Assert.True(plan.IsValid);
        var retrieval = plan.Templates.Single(t => t.Kind == TemplateKind.Retrieval);
        Assert.Equal("route:analysts", retrieval.Overrides["/answer/model"]!.GetValue<string>());
        Assert.Equal("local", retrieval.Overrides["/graph/mode"]!.GetValue<string>());
        Assert.Equal("route:analysts", plan.Templates.Single(t => t.Kind == TemplateKind.Extraction).Overrides["/model"]!.GetValue<string>());
        Assert.Equal("supplier-contracts@2", plan.Templates.Single(t => t.Kind == TemplateKind.Ontology).Reference);
        Assert.False(plan.Templates.Single(t => t.Kind == TemplateKind.Compilation).NeedsOverride);
    }

    [Fact]
    public void A_value_equal_to_its_default__writes_nothing()
    {
        var plan = Model().Plan(new JsonObject { ["graphMode"] = "mixed", ["topK"] = 8 });

        Assert.All(plan.Templates, t => Assert.False(t.NeedsOverride));
    }

    [Theory]
    [InlineData("""{"graphMode":"sideways"}""", "/graphMode")]
    [InlineData("""{"topK":0}""", "/topK")]
    [InlineData("""{"topK":2.5}""", "/topK")]
    [InlineData("""{"chatModel":3}""", "/chatModel")]
    [InlineData("""{"colour":"red"}""", "/colour")]
    public void Invalid_parameters__are_refused_with_where(string given, string location)
    {
        var plan = Model().Plan((JsonObject)JsonNode.Parse(given)!);

        Assert.False(plan.IsValid);
        Assert.Contains(plan.Findings, f => f.Code == "profile.parameters_invalid" && f.Pointer == location);
    }

    [Fact]
    public void Overrides__are_written_at_their_pointers__creating_objects_on_the_way()
    {
        var template = (JsonObject)JsonNode.Parse("""{"kind":"retrieval","answer":{"maxOutputTokens":500}}""")!;

        var written = ProfileModel.ApplyOverrides(template, new Dictionary<string, JsonNode?> { ["/answer/model"] = "route:x", ["/graph/mode"] = "local" });

        Assert.Equal("""{"answer":{"maxOutputTokens":500,"model":"route:x"},"graph":{"mode":"local"},"kind":"retrieval"}""", TemplateCanonical.Text(written));
        Assert.Null(template["graph"]);
    }

    [Fact]
    public void TPL_651_and_652__bad_defaults_unknown_placeholders_and_bindings__are_found()
    {
        var findings = Model("""
            template: prism.rag/1.0
            kind: profile
            parameters:
              type: object
              properties:
                topK: { type: integer, minimum: 1, default: 0 }
            ingestion: ["{{template}}"]
            retrieval: builtin/hybrid@1
            bindings:
              model: [ "retrieval:/answer/model" ]
              topK: [ "nowhere" ]
            """).Validate();

        Assert.Contains(findings, f => f.Code == "TPL-651" && f.Pointer == "/parameters/properties/topK/default");
        Assert.Contains(findings, f => f.Code == "TPL-652" && f.Pointer == "/ingestion/0");
        Assert.Contains(findings, f => f.Code == "TPL-652" && f.Pointer == "/bindings/model");
        Assert.Contains(findings, f => f.Code == "TPL-652" && f.Pointer == "/bindings/topK/0");
    }
}

/// <summary>The built-in ontologies, profiles and retrieval templates (C4.10, C5.10).</summary>
[Trait("Category", "Unit")]
public sealed class BuiltInTemplateCatalogueTests
{
    [Fact]
    public void Every_built_in__is_in_its_kinds_folder__and_named_as_its_file()
    {
        Assert.NotEmpty(BuiltinTemplates.All);
        foreach (var template in BuiltinTemplates.All)
        {
            Assert.Equal(template.Kind, template.Document.Kind);
            Assert.Equal($"builtin/{template.Reference.Name}", template.Document.Name);
        }
    }

    [Fact]
    public void The_built_in_ontologies__are_valid__and_one_that_extends_adds_to_its_parent()
    {
        var ontologies = BuiltinTemplates.All.Where(t => t.Kind == TemplateKind.Ontology).ToList();
        Assert.Equal(["biomedical", "general", "legal", "organisation"], ontologies.Select(o => o.Reference.Name).Order(StringComparer.Ordinal));

        foreach (var ontology in ontologies)
        {
            var model = OntologyModel.From(BuiltinTemplates.Resolve(ontology));
            Assert.Empty(model.Findings);
        }

        var organisation = OntologyModel.From(BuiltinTemplates.Resolve(ontologies.Single(o => o.Reference.Name == "organisation")));
        Assert.Contains(organisation.EntityTypes, e => e.Name == "Place");
        Assert.Contains(organisation.EntityTypes, e => e.Name == "Team");
        Assert.Equal("A named person: an employee, contractor, customer or contact", organisation.Entity("Person")!.Description);
    }

    [Fact]
    public void The_built_in_profiles__are_valid__cover_every_architecture__and_name_built_in_retrieval_templates()
    {
        var profiles = BuiltinTemplates.All.Where(t => t.Kind == TemplateKind.Profile).ToList();
        var models = profiles.Select(p => ProfileModel.From(BuiltinTemplates.Resolve(p))).ToList();

        Assert.Equal(["agentic", "corrective", "graph", "hybrid", "naive", "structured", "wiki"], models.Select(m => m.Architecture).Order(StringComparer.Ordinal));
        foreach (var model in models)
        {
            Assert.Empty(model.Validate());
            Assert.True(model.Plan(null).IsValid);
            var retrieval = TemplateReference.Parse(model.Retrieval!);
            Assert.NotNull(BuiltinTemplates.Find(TemplateKind.Retrieval, retrieval));
        }
    }
}

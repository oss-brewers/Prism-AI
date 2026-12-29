using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Tests;

/// <summary>The canonical form of RFC 8785 and the identity of a template (C4.1).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateCanonicalTests
{
    [Theory]
    [InlineData(0.0, "0")]
    [InlineData(1.0, "1")]
    [InlineData(-1.5, "-1.5")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(123456789012345680000.0, "123456789012345680000")]
    [InlineData(0.000001, "0.000001")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(4.5e-7, "4.5e-7")]
    [InlineData(333333333.3333333, "333333333.3333333")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(1.7976931348623157e308, "1.7976931348623157e+308")]
    [InlineData(9007199254740992.0, "9007199254740992")]
    [InlineData(295147905179352830000.0, "295147905179352830000")]
    public void Numbers__are_written_as_ecmascript_writes_them(double value, string expected) =>
        Assert.Equal(expected, TemplateCanonical.Number(value));

    [Fact]
    public void Members__are_sorted_by_utf16_code_units__and_whitespace_is_dropped()
    {
        // The sorting vector of RFC 8785, section 3.2.3.
        var node = JsonNode.Parse("""{"\u20ac":"Euro Sign","\r":"Carriage Return","\ufb33":"Hebrew Letter Dalet With Dagesh","1":"One","\ud83d\ude00":"Emoji: Grinning Face","\u0080":"Control","\u00f6":"Latin Small Letter O With Diaeresis"}""");

        var text = TemplateCanonical.Text(node);

        Assert.Equal("{\"\\r\":\"Carriage Return\",\"1\":\"One\",\"\u0080\":\"Control\",\"\u00f6\":\"Latin Small Letter O With Diaeresis\",\"\u20ac\":\"Euro Sign\",\"\ud83d\ude00\":\"Emoji: Grinning Face\",\"\ufb33\":\"Hebrew Letter Dalet With Dagesh\"}", text);
    }

    [Fact]
    public void Strings__escape_only_quote_backslash_and_control_characters()
    {
        var node = new JsonObject { ["s"] = "a\"b\\c\u0001\u001f/é\n" };

        Assert.Equal("{\"s\":\"a\\\"b\\\\c\\u0001\\u001f/é\\n\"}", TemplateCanonical.Text(node));
    }

    [Fact]
    public void Null_and_absent__are_equal__and_lists_keep_their_order()
    {
        var a = JsonNode.Parse("""{"a":1,"b":null,"c":[3,1,2]}""");
        var b = JsonNode.Parse("""{"c":[3,1,2],"a":1.0}""");
        var c = JsonNode.Parse("""{"a":1,"c":[1,2,3]}""");

        Assert.Equal(TemplateCanonical.Hash(a), TemplateCanonical.Hash(b));
        Assert.NotEqual(TemplateCanonical.Hash(a), TemplateCanonical.Hash(c));
    }

    [Fact]
    public void Identity__ignores_name_description_and_labels()
    {
        var a = (JsonObject)JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","name":"a","description":"one","labels":{"x":"1"},"stages":{"chunk":{"chunker":"token"}}}""")!;
        var b = (JsonObject)JsonNode.Parse("""{"template":"prism.rag/1.0","kind":"ingestion","name":"b","stages":{"chunk":{"chunker":"token"}}}""")!;

        Assert.Equal(TemplateCanonical.Identity(a), TemplateCanonical.Identity(b));
        Assert.Matches("^[0-9a-f]{64}$", TemplateCanonical.Identity(a));
    }

    [Fact]
    public void Identity__changes_with_any_behaviour_bearing_value()
    {
        Gen.Int[1, 2000].Sample(size =>
        {
            var a = Ingestion(size);
            var b = Ingestion(size + 1);
            Assert.NotEqual(TemplateCanonical.Identity(a), TemplateCanonical.Identity(b));
        });
    }

    private static JsonObject Ingestion(int chunkSize) => new()
    {
        ["template"] = "prism.rag/1.0",
        ["kind"] = "ingestion",
        ["stages"] = new JsonObject { ["chunk"] = new JsonObject { ["chunker"] = "token", ["chunkSize"] = chunkSize } },
    };
}

/// <summary>Inheritance (L04, section 3).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateMergeTests
{
    [Fact]
    public void Objects_merge__lists_replace__null_removes()
    {
        var parent = (JsonObject)JsonNode.Parse("""{"stages":{"parse":{"parser":"auto"},"chunk":{"chunker":"token","chunkSize":512},"enrich":[{"enricher":"keywords"}]},"budgets":{"pages":100}}""")!;
        var child = (JsonObject)JsonNode.Parse("""{"stages":{"chunk":{"chunkSize":256},"enrich":[{"enricher":"questions"}]},"budgets":null}""")!;

        var merged = TemplateMerge.Merge(parent, child);

        Assert.Equal("""{"stages":{"chunk":{"chunkSize":256,"chunker":"token"},"enrich":[{"enricher":"questions"}],"parse":{"parser":"auto"}}}""", TemplateCanonical.Text(merged));
        Assert.Equal(512, parent["stages"]!["chunk"]!["chunkSize"]!.GetValue<int>());
    }

    [Fact]
    public void A_pointer__maps_back_to_the_child__or_to_extends_when_inherited()
    {
        var child = (JsonObject)JsonNode.Parse("""{"extends":"builtin/general@1","stages":{"chunk":{"chunkSize":0},"enrich":[{"enricher":"x"}]}}""")!;

        Assert.Equal("/stages/chunk/chunkSize", TemplateMerge.MapPointer(child, "/stages/chunk/chunkSize"));
        Assert.Equal("/stages/enrich/0", TemplateMerge.MapPointer(child, "/stages/enrich/0/model"));
        Assert.Equal("/stages/enrich/0/enricher", TemplateMerge.MapPointer(child, "/stages/enrich/0/enricher"));
        Assert.Equal("/extends", TemplateMerge.MapPointer(child, "/stages/parse/parser"));
    }

    [Fact]
    public void Defaults__fill_what_the_template_is_silent_about__and_never_override()
    {
        var resolved = (JsonObject)JsonNode.Parse("""{"stages":{"chunk":{"chunker":"title"}}}""")!;

        var applied = TemplateDefaults.Apply(TemplateKind.Ingestion, resolved);

        Assert.Equal("title", applied["stages"]!["chunk"]!["chunker"]!.GetValue<string>());
        Assert.Equal("auto", applied["stages"]!["parse"]!["parser"]!.GetValue<string>());
        Assert.Equal(1, TemplateDefaults.Version);
    }
}

/// <summary>References to templates (L04, section 4).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateReferenceTests
{
    [Theory]
    [InlineData("supplier-contracts", "supplier-contracts", false, null, null)]
    [InlineData("supplier-contracts@3", "supplier-contracts", false, 3, null)]
    [InlineData("builtin/paper@1", "paper", true, 1, null)]
    [InlineData("paper@sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", "paper", false, null, "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    public void Valid_references__are_read__and_written_back_alike(string text, string name, bool builtIn, int? version, string? identity)
    {
        var reference = TemplateReference.Parse(text);

        Assert.Equal(new TemplateReference(name, builtIn, version, identity), reference);
        Assert.Equal(text, reference.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper")]
    [InlineData("builtin/paper")]
    [InlineData("paper@0")]
    [InlineData("paper@01")]
    [InlineData("paper@sha256:abc")]
    [InlineData("paper@latest")]
    [InlineData(" paper")]
    [InlineData("a/b@1")]
    public void Invalid_references__are_refused(string text) => Assert.False(TemplateReference.TryParse(text, out _));
}

/// <summary>Templates written in YAML (C4.1).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateYamlTests
{
    [Fact]
    public void A_yaml_template_and_its_json_form__have_one_identity()
    {
        const string yaml = """
            template: prism.rag/1.0
            kind: extraction
            name: supplier-terms
            scope: document
            skill: supplier-terms
            input: { select: spread, chunks: 12 }
            output:
              target: metadata
              schema:
                type: object
                properties:
                  supplier: { type: string, description: "The supplier's legal name" }
                  renewal: { type: boolean }
            limits: { rounds: 0, maxOutputTokens: 800 }
            """;
        const string json = """
            {"template":"prism.rag/1.0","kind":"extraction","name":"another","scope":"document","skill":"supplier-terms",
             "input":{"select":"spread","chunks":12},
             "output":{"target":"metadata","schema":{"type":"object","properties":{"supplier":{"type":"string","description":"The supplier's legal name"},"renewal":{"type":"boolean"}}}},
             "limits":{"rounds":0,"maxOutputTokens":800}}
            """;

        var fromYaml = TemplateReader.Read(yaml);
        var fromJson = TemplateReader.Read(json);

        Assert.Equal(TemplateKind.Extraction, fromYaml.Kind);
        Assert.Equal(TemplateCanonical.Identity(fromJson.Root), TemplateCanonical.Identity(fromYaml.Root));
    }

    [Fact]
    public void Quoted_scalars_stay_strings__plain_ones_are_typed()
    {
        var node = TemplateYaml.Read("a: 'true'\nb: true\nc: \"12\"\nd: 12\ne: 1.5\nf: ~\ng: 1.0.3\n") as JsonObject;

        Assert.Equal(JsonValueKind.String, node!["a"]!.GetValueKind());
        Assert.Equal(JsonValueKind.True, node["b"]!.GetValueKind());
        Assert.Equal(JsonValueKind.String, node["c"]!.GetValueKind());
        Assert.Equal(12, node["d"]!.GetValue<long>());
        Assert.Equal(1.5, node["e"]!.GetValue<double>());
        Assert.Null(node["f"]);
        Assert.Equal("1.0.3", node["g"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("a: [1,\n")]
    [InlineData("a: 1\n---\nb: 2\n")]
    [InlineData("- just\n- a list\n")]
    [InlineData("a: 1\na: 2\n")]
    public void What_is_not_one_yaml_object__is_refused(string yaml) => Assert.Throws<FormatException>(() => TemplateReader.Read(yaml));

    [Fact]
    public void A_template_that_nests_too_deeply__is_refused()
    {
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 14)) + "1" + new string('}', 14);

        Assert.Throws<FormatException>(() => TemplateReader.Read(deep));
    }
}

/// <summary>The kinds' schemas are embedded (L04, section 1).</summary>
[Trait("Category", "Unit")]
public sealed class TemplateSchemaTests
{
    [Fact]
    public void Every_kind__has_its_schema()
    {
        foreach (var kind in TemplateKinds.All)
        {
            var schema = TemplateSchemas.For(kind);
            Assert.Equal(kind.ToWire(), schema.GetProperty("properties").GetProperty("kind").GetProperty("const").GetString());
        }
    }

    [Fact]
    public void Kinds__read_and_write_their_wire_names()
    {
        foreach (var kind in TemplateKinds.All)
        {
            Assert.True(TemplateKinds.TryParse(kind.ToWire(), out var read));
            Assert.Equal(kind, read);
        }

        Assert.False(TemplateKinds.TryParse("Ingestion", out _));
    }
}

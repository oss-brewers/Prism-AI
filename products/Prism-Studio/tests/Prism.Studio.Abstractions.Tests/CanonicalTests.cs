using System.Text;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Canvas;

namespace Prism.Studio.Abstractions.Tests;

/// <summary>T1.2: the canonical form of RFC 8785 and its hash (L03, section 1).</summary>
public sealed class CanonicalTests
{
    // RFC 8785, section 3.2.2.3: IEEE 754 doubles by their bits, and the text ECMAScript writes for each.
    [Theory]
    [InlineData(0x0000000000000000UL, "0")]
    [InlineData(0x8000000000000000UL, "0")]
    [InlineData(0x0000000000000001UL, "5e-324")]
    [InlineData(0x8000000000000001UL, "-5e-324")]
    [InlineData(0x7fefffffffffffffUL, "1.7976931348623157e+308")]
    [InlineData(0xffefffffffffffffUL, "-1.7976931348623157e+308")]
    [InlineData(0x4340000000000000UL, "9007199254740992")]
    [InlineData(0xc340000000000000UL, "-9007199254740992")]
    [InlineData(0x4430000000000000UL, "295147905179352830000")]
    [InlineData(0x44b52d02c7e14af6UL, "1e+23")]
    [InlineData(0x444b1ae4d6e2ef50UL, "1e+21")]
    [InlineData(0x3eb0c6f7a0b5ed8dUL, "0.000001")]
    [InlineData(0x41b3de4355555555UL, "333333333.3333333")]
    [InlineData(0xbecbf647612f3696UL, "-0.0000033333333333333333")]
    [InlineData(0x43143ff3c1cb0959UL, "1424953923781206.2")]
    public void Numbers_are_written_as_the_rfc_test_vectors_say(ulong bits, string expected) =>
        Canonical.Number(BitConverter.UInt64BitsToDouble(bits)).Should().Be(expected);

    [Theory]
    [InlineData(1.0, "1")]
    [InlineData(4.5, "4.5")]
    [InlineData(0.002, "0.002")]
    [InlineData(1e-27, "1e-27")]
    [InlineData(1e30, "1e+30")]
    [InlineData(123456789012.0, "123456789012")]
    [InlineData(-12.25, "-12.25")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(1e-6, "0.000001")]
    [InlineData(1e-7, "1e-7")]
    public void Numbers_take_the_shortest_form_that_reads_back(double value, string expected) =>
        Canonical.Number(value).Should().Be(expected);

    [Fact]
    public void A_number_that_is_not_finite_is_refused()
    {
        FluentActions.Invoking(() => Canonical.Number(double.NaN)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => Canonical.Number(double.PositiveInfinity)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void The_rfc_example_of_numbers_strings_and_literals()
    {
        // RFC 8785, section 3.2.3 (with a property order that the canonical form sorts).
        var input = JsonNode.Parse("""
            {"numbers":[333333333.33333329,1E30,4.50,2e-3,0.000000000000000000000000001],
             "string":"\u20ac$\u000F\u000aA'\u0042\u0022\u005c\\\"\/",
             "literals":[null,true,false]}
            """);
        Canonical.Text(input).Should().Be("{\"literals\":[null,true,false],\"numbers\":[333333333.3333333,1e+30,4.5,0.002,1e-27],\"string\":\"€$\\u000f\\nA'B\\\"\\\\\\\\\\\"/\"}");
    }

    [Fact]
    public void Members_are_sorted_by_utf16_code_unit()
    {
        // RFC 8785, section 3.2.3: the sorting example.
        var input = JsonNode.Parse("""
            {"\u20ac":"Euro Sign","\r":"Carriage Return","\ufb33":"Hebrew Letter Dalet With Dagesh","1":"One",
             "\ud83d\ude00":"Emoji: Grinning Face","\u0080":"Control","\u00f6":"Latin Small Letter O With Diaeresis"}
            """);
        var keys = Canonical.Text(input);
        var order = new[] { "\\r", "1", "\u0080", "\u00f6", "\u20ac", "\ud83d\ude00", "\ufb33" }.Select(k => keys.IndexOf("\"" + k + "\"", StringComparison.Ordinal)).ToList();
        order.Should().BeInAscendingOrder().And.NotContain(-1);
    }

    [Fact]
    public void Control_characters_take_the_short_escape_or_lower_case_hexadecimal() =>
        Canonical.Text(JsonValue.Create("\b\f\n\r\t\u0001\u001f")).Should().Be("\"\\b\\f\\n\\r\\t\\u0001\\u001f\"");

    [Fact]
    public void A_null_member_equals_a_missing_one_but_a_null_in_an_array_is_kept()
    {
        Canonical.Hash(JsonNode.Parse("""{"a":1,"b":null}""")).Should().Be(Canonical.Hash(JsonNode.Parse("""{"a":1}""")));
        Canonical.Text(JsonNode.Parse("""[1,null]""")).Should().Be("[1,null]");
        Canonical.Text(null).Should().Be("null");
    }

    [Fact]
    public void The_bytes_are_utf8_without_a_byte_order_mark()
    {
        var bytes = Canonical.Bytes(JsonValue.Create("é"));
        bytes.Should().Equal(Encoding.UTF8.GetBytes("\"é\""));
    }

    [Fact]
    public void Values_made_in_code_and_values_parsed_are_equal()
    {
        var made = new JsonObject { ["n"] = 4.5m, ["i"] = 7L, ["f"] = 0.25f, ["d"] = 2e-3, ["s"] = "x", ["t"] = true };
        Canonical.Text(made).Should().Be(Canonical.Text(JsonNode.Parse("""{"n":4.50,"i":7,"f":0.25,"d":0.002,"s":"x","t":true}""")));
    }

    [Fact]
    public void The_hash_is_sha256_in_lower_case_hexadecimal() =>
        Canonical.Hash(JsonNode.Parse("{}")).Should().Be("44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a");

    [Fact]
    public void A_workspace_is_part_of_an_agent_version()
    {
        var plan = JsonNode.Parse("""{"name":"support--triage"}""");
        var acme = Canonical.HashFor(new WorkspaceId("acme"), plan);
        acme.Should().HaveLength(64).And.NotBe(Canonical.Hash(plan));
        acme.Should().NotBe(Canonical.HashFor(new WorkspaceId("globex"), plan));
        acme.Should().Be(Canonical.HashFor(new WorkspaceId("acme"), JsonNode.Parse("""{ "name" : "support--triage" }""")));
        FluentActions.Invoking(() => Canonical.HashFor(default, plan)).Should().Throw<ArgumentException>();
    }

    private const string Document = """
        {"schemaVersion":"2.0","kind":"flow","settings":{},
         "variables":{"conversation":[{"key":"b"},{"key":"a"}],"environment":[{"key":"z","secret":true,"credential":"z"},{"key":"y","value":"1"}]},
         "nodes":[{"id":"reply","type":"message","config":{"text":"hi"}},{"id":"begin","type":"begin"},
                  {"id":"each","type":"iteration","body":{"nodes":[{"id":"y","type":"text"},{"id":"x","type":"text"}],"edges":[{"from":"y","to":"x"},{"from":"x","to":"y","port":"error"}]}}],
         "edges":[{"from":"begin","to":"reply"},{"from":"begin","to":"each","port":"default"},{"from":"begin","to":"each","port":"error"}],
         "layout":{"reply":{"x":10,"y":20}},"x-ui-zoom":1.5,"x-other":true}
        """;

    [Fact]
    public void A_canvas_document_ignores_layout_ui_data_and_the_order_of_its_sorted_arrays()
    {
        var reordered = """
            {"x-other":true,"kind":"flow","schemaVersion":"2.0","settings":{},
             "variables":{"environment":[{"key":"y","value":"1"},{"key":"z","secret":true,"credential":"z"}],"conversation":[{"key":"a"},{"key":"b"}]},
             "edges":[{"from":"begin","to":"each","port":"error"},{"port":"default","from":"begin","to":"each"},{"from":"begin","to":"reply"}],
             "nodes":[{"id":"each","type":"iteration","body":{"edges":[{"from":"x","to":"y","port":"error"},{"from":"y","to":"x"}],"nodes":[{"id":"x","type":"text"},{"id":"y","type":"text"}]}},
                      {"id":"begin","type":"begin"},{"type":"message","id":"reply","config":{"text":"hi"}}],
             "layout":{"reply":{"x":99,"y":99}}}
            """;
        Canonical.Hash(JsonNode.Parse(Document), CanonicalForm.CanvasDocument)
            .Should().Be(Canonical.Hash(JsonNode.Parse(reordered), CanonicalForm.CanvasDocument));
    }

    [Fact]
    public void What_a_reader_fills_in_is_left_out_of_a_documents_form()
    {
        // T5.1: the members a reader gives their value when absent (the port default, an empty config, settings, variables or edges, a
        // variable of type string, an entry that is not secret) are left out, so that a document written back from the typed model hashes as
        // the document it was read from.
        var explicitPort = JsonNode.Parse("""{"nodes":[{"id":"a","type":"t","config":{}}],"edges":[{"from":"a","to":"b","port":"default"}],"settings":{},"variables":{"conversation":[{"key":"k","type":"string"}],"environment":[{"key":"e","secret":false}]}}""");
        var implicitPort = JsonNode.Parse("""{"nodes":[{"id":"a","type":"t"}],"edges":[{"from":"a","to":"b"}],"variables":{"conversation":[{"key":"k"}],"environment":[{"key":"e"}]}}""");
        Canonical.Hash(explicitPort, CanonicalForm.CanvasDocument).Should().Be(Canonical.Hash(implicitPort, CanonicalForm.CanvasDocument));
        Canonical.Text(JsonNode.Parse("""{"nodes":[],"edges":[]}"""), CanonicalForm.CanvasDocument).Should().Be("""{"nodes":[]}""");
    }

    [Fact]
    public void A_default_of_a_nodes_configuration_is_still_a_property()
    {
        // L03, section 1: a property that equals its schema's default is still a property; the compilers apply defaults.
        var explicitValue = JsonNode.Parse("""{"nodes":[{"id":"a","type":"t","config":{"retries":0,"mode":"conversational"}}]}""");
        var implicitValue = JsonNode.Parse("""{"nodes":[{"id":"a","type":"t","config":{"mode":"conversational"}}]}""");
        Canonical.Hash(explicitValue, CanonicalForm.CanvasDocument).Should().NotBe(Canonical.Hash(implicitValue, CanonicalForm.CanvasDocument));
        Canonical.Text(JsonNode.Parse("""{"edges":[{"from":"a","to":"b","port":"other"}],"variables":{"conversation":[{"key":"k","type":"number"}],"environment":[{"key":"e","secret":true}]}}"""), CanonicalForm.CanvasDocument)
            .Should().Contain("\"port\":\"other\"").And.Contain("\"type\":\"number\"").And.Contain("\"secret\":true");
    }

    [Fact]
    public void The_document_form_keeps_names_and_other_extension_data_and_leaves_the_original_unchanged()
    {
        var document = JsonNode.Parse(Document)!;
        var text = Canonical.Text(document, CanonicalForm.CanvasDocument);
        text.Should().Contain("\"x-other\":true").And.NotContain("layout").And.NotContain("x-ui-zoom");
        document["layout"].Should().NotBeNull("the caller's document is not changed");
        Canonical.Text(document).Should().Contain("layout", "the plain form keeps everything");
    }

    [Theory]
    [InlineData("/nodes/0/config/text", "bye")]
    [InlineData("/nodes/0/name", "Reply")]
    [InlineData("/edges/0/port", "error")]
    [InlineData("/settings/x", "1")]
    public void Any_other_difference_changes_the_hash(string pointer, string value)
    {
        var changed = JsonNode.Parse(Document)!;
        var parts = pointer.Trim('/').Split('/');
        var target = changed;
        foreach (var part in parts[..^1])
        {
            target = int.TryParse(part, out var index) ? target[index]! : target[part]!;
        }

        target[parts[^1]] = value;
        Canonical.Hash(changed, CanonicalForm.CanvasDocument).Should().NotBe(Canonical.Hash(JsonNode.Parse(Document), CanonicalForm.CanvasDocument));
    }

    private static readonly Gen<string> Name = Gen.String[Gen.Char['a', 'z'], 1, 6];

    private static readonly Gen<JsonNode?> Leaf = Gen.OneOf(
        Gen.Int[-1000, 1000].Select(i => (JsonNode?)JsonValue.Create(i)),
        Gen.Double[-1e6, 1e6].Select(d => (JsonNode?)JsonValue.Create(d)),
        Name.Select(s => (JsonNode?)JsonValue.Create(s)),
        Gen.Bool.Select(b => (JsonNode?)JsonValue.Create(b)));

    private static readonly Gen<(string Key, JsonNode? Value)[]> Members =
        Gen.Select(Name, Leaf).Array[0, 6].Select(a => a.DistinctBy(m => m.Item1).ToArray());

    [Fact]
    public void Member_order_never_changes_the_hash_and_a_changed_value_always_does() =>
        Members.Sample(members =>
        {
            var forward = new JsonObject();
            var backward = new JsonObject();
            foreach (var (key, value) in members)
            {
                forward[key] = value?.DeepClone();
            }

            foreach (var (key, value) in members.Reverse())
            {
                backward[key] = value?.DeepClone();
            }

            Canonical.Hash(forward).Should().Be(Canonical.Hash(backward));
            var changed = (JsonObject)forward.DeepClone();
            changed["zz-added"] = 1;
            Canonical.Hash(changed).Should().NotBe(Canonical.Hash(forward));
        });

    [Fact]
    public void Node_and_edge_order_never_changes_a_documents_hash() =>
        Gen.Int[1, 8].SelectMany(count => Gen.Shuffle(Enumerable.Range(0, count).ToArray()).Select(order => (count, order))).Sample(t =>
        {
            JsonObject Make(IEnumerable<int> order)
            {
                var nodes = new JsonArray();
                var edges = new JsonArray();
                foreach (var i in order)
                {
                    nodes.Add(new JsonObject { ["id"] = $"n{i}", ["type"] = "text", ["config"] = new JsonObject { ["v"] = i } });
                    edges.Add(new JsonObject { ["from"] = $"n{i}", ["to"] = $"n{(i + 1) % t.count}" });
                }

                return new JsonObject { ["schemaVersion"] = "2.0", ["kind"] = "flow", ["nodes"] = nodes, ["edges"] = edges };
            }

            Canonical.Hash(Make(t.order), CanonicalForm.CanvasDocument).Should().Be(Canonical.Hash(Make(Enumerable.Range(0, t.count)), CanonicalForm.CanvasDocument));
        });

    [Fact]
    public void A_document_that_is_not_an_object_takes_the_plain_form() =>
        Canonical.Text(JsonNode.Parse("[2,1]"), CanonicalForm.CanvasDocument).Should().Be("[2,1]");
}

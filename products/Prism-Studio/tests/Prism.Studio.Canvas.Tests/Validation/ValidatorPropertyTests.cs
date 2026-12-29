using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Tests.Validation;

/// <summary>Properties of the validator over generated documents (T5.5): it never throws, and its findings are in their order.</summary>
public sealed class ValidatorPropertyTests
{
    private static Gen<T> Pick<T>(params T[] items) => Gen.Int[0, items.Length - 1].Select(i => items[i]);

    private static readonly string[] Types = ["begin", "message", "agent", "switch", "loop", "iteration", "parallel", "code", "nope", "tool", "dataset", "parse", "lead", "member"];
    private static readonly string[] Texts = ["hi", "{{begin.query}}", "{{a.text}}", "{{ x. }}", "{{conv.k}}", "{{env.s}}", "{{item.value}}", "{{loop.index}}", "{{n1.text | shout}}", "{% if x %}"];

    private static readonly Gen<JsonNode?> Value = Gen.OneOf<JsonNode?>(
        Gen.Int[0, 0].Select(_ => (JsonNode?)null), Gen.Int[-5, 20].Select(i => (JsonNode?)JsonValue.Create(i)), Gen.Bool.Select(b => (JsonNode?)JsonValue.Create(b)),
        Pick(Texts).Select(t => (JsonNode?)JsonValue.Create(t)), Gen.Int[0, 0].Select(_ => (JsonNode?)new JsonObject()), Gen.Int[0, 0].Select(_ => (JsonNode?)new JsonArray()));

    private static readonly Gen<JsonNode> Node = Gen.Select(Gen.Int[0, 12], Pick(Types), Gen.Bool, Value, Pick(Texts), (id, type, named, extra, text) =>
    {
        var node = new JsonObject { ["id"] = id == 0 ? "begin" : $"n{id}", ["type"] = type, ["config"] = new JsonObject { ["text"] = text, ["mode"] = "task", ["x"] = extra?.DeepClone() } };
        if (named)
        {
            node["name"] = id % 3 == 0 ? JsonValue.Create(id) : JsonValue.Create("Step");
        }

        return (JsonNode)node;
    });

    private static readonly Gen<JsonNode> Edge = Gen.Select(Gen.Int[0, 12], Gen.Int[0, 12], Pick<string?>(null, "else", "error", "yes", "loop:next"), (from, to, port) =>
    {
        var edge = new JsonObject { ["from"] = from == 0 ? "begin" : $"n{from}", ["to"] = to == 0 ? "begin" : $"n{to}" };
        if (port is not null)
        {
            edge["port"] = port;
        }

        return (JsonNode)edge;
    });

    private static readonly Gen<JsonObject> Document = Gen.Select(Pick("agent", "team", "flow", "context", "robot"), Node.Array[0, 12], Edge.Array[0, 16], Gen.Int[0, 9], (kind, nodes, edges, shape) =>
    {
        var document = new JsonObject
        {
            ["schemaVersion"] = shape == 9 ? "1.0" : "2.0",
            ["kind"] = kind,
            ["settings"] = shape == 8 ? new JsonObject { ["pattern"] = "supervisor" } : new JsonObject(),
            ["variables"] = new JsonObject { ["conversation"] = new JsonArray(new JsonObject { ["key"] = "k" }), ["environment"] = new JsonArray(new JsonObject { ["key"] = "s", ["secret"] = true, ["credential"] = "c" }) },
            ["nodes"] = new JsonArray([.. nodes]),
            ["edges"] = shape == 7 ? new JsonObject() : new JsonArray([.. edges]),
        };
        if (shape == 6 && nodes.Length > 1)
        {
            // A body, so that nesting and containers are exercised.
            document["nodes"]![0]!["body"] = new JsonObject { ["nodes"] = new JsonArray(nodes[1].DeepClone()), ["edges"] = new JsonArray() };
        }

        return document;
    });

    private static readonly ValidationContext Context = new()
    {
        Nodes = RuleTests.Catalogue,
        Capabilities = new HashSet<string> { NodeCapabilities.Context },
        Solution = new SolutionIndex(),
        Catalogue = new CatalogueIndex(),
    };

    [Fact]
    public void The_validator_never_throws_and_its_findings_are_in_order()
    {
        Document.Sample(document =>
        {
            var findings = new CanvasValidator().Validate(document, Context).Findings;

            var keys = findings.Select(f => (RuleCatalogue.Find(f.Code)!.Pass, f.NodeId ?? string.Empty, f.Pointer, f.Code)).ToList();
            keys.Should().BeInAscendingOrder(Comparer<(int, string, string, string)>.Create((a, b) =>
                a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1)
                : string.CompareOrdinal(a.Item2, b.Item2) is var n and not 0 ? n
                : string.CompareOrdinal(a.Item3, b.Item3) is var p and not 0 ? p
                : string.CompareOrdinal(a.Item4, b.Item4)));
            findings.Should().OnlyContain(f => RuleCatalogue.Find(f.Code) != null);
        }, iter: 400);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin","config":3}],"edges":[]}""")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"loop","body":7}],"edges":[]}""")]
    [InlineData("""{"schemaVersion":"2.0","kind":"team","settings":7,"nodes":[],"edges":[]}""")]
    [InlineData("""{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"begin","type":"begin","config":{"x":1e400}}],"edges":[]}""")]
    public void A_malformed_document_gives_findings_not_an_exception(string json)
    {
        var act = () => new CanvasValidator().Validate(JsonNode.Parse(json), Context);

        act.Should().NotThrow().Which.Findings.Should().NotBeEmpty();
    }

    [Fact]
    public void Only_a_null_context_is_an_exception()
    {
        var act = () => new CanvasValidator().Validate(JsonNode.Parse("{}"), null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void The_findings_of_one_document_are_the_same_each_time()
    {
        Document.Sample(document =>
        {
            var first = new CanvasValidator().Validate(document, Context).Findings;
            var second = new CanvasValidator().Validate(document.DeepClone(), Context).Findings;

            second.Select(f => (f.Code, f.NodeId, f.Pointer)).Should().Equal(first.Select(f => (f.Code, f.NodeId, f.Pointer)));
        }, iter: 100);
    }
}

/// <summary>Severity by stage (L03, section 3.2): passes 1 to 5 as the rule says; pass 6 warns in a draft, refuses at publication, and refuses
/// before a test unless the policy says tests need not obey it.</summary>
public sealed class SeverityByStageTests
{
    private sealed class Strict : IPolicyJudge
    {
        private static readonly IReadOnlyList<Finding> No = [new Finding("policy.x", FindingSeverity.Error, null, "", "policy.x")];

        public IReadOnlyList<Finding> Model(string target) => No;

        public IReadOnlyList<Finding> Tool(string name, string risk) => [];

        public IReadOnlyList<Finding> McpServer(string host) => [];

        public IReadOnlyList<Finding> Sandbox(string profile, string isolation, JsonElement limits) => [];

        public IReadOnlyList<Finding> Limits(LimitSettings limits) => [];

        public IReadOnlyList<string> RequiredGuardrails => ["pii"];

        public IReadOnlyList<Finding> Context(string binding) => [];

        public IReadOnlyList<Finding> Host(string host) => [];
    }

    private static readonly JsonNode Agent = JsonNode.Parse("""
        {"schemaVersion":"2.0","kind":"agent","nodes":[{"id":"agent","type":"agent","config":{"instructions":"x","model":"default"}},{"id":"s","type":"sandbox","config":{"profile":"p"}}],"edges":[]}
        """)!;

    private static IReadOnlyList<Finding> Findings(PublicationStage stage, bool obey = true, IReadOnlySet<string>? workspace = null) =>
        new CanvasValidator().Validate(Agent, new ValidationContext
        {
            Nodes = RuleTests.Catalogue,
            Capabilities = new HashSet<string> { NodeCapabilities.Sandbox, NodeCapabilities.Context },
            WorkspaceCapabilities = workspace,
            Policy = new Strict(),
            Stage = stage,
            TestsObeyPolicy = obey,
        }).Findings;

    [Theory]
    [InlineData(PublicationStage.Draft, true, FindingSeverity.Warning)]
    [InlineData(PublicationStage.Test, true, FindingSeverity.Error)]
    [InlineData(PublicationStage.Test, false, FindingSeverity.Warning)]
    [InlineData(PublicationStage.Publish, true, FindingSeverity.Error)]
    [InlineData(PublicationStage.Publish, false, FindingSeverity.Error)]
    public void Pass_six_takes_its_severity_from_the_stage(PublicationStage stage, bool obey, FindingSeverity severity)
    {
        var findings = Findings(stage, obey);

        findings.Single(f => f.Code == "CNV-601").Severity.Should().Be(severity);
        findings.Single(f => f.Code == "CNV-606").Severity.Should().Be(FindingSeverity.Info, "a required guardrail is information at every stage");
        findings.Where(f => f.Code == "CNV-211").Should().AllSatisfy(f => f.Severity.Should().Be(FindingSeverity.Error), "passes 1 to 5 are as the rule says");
    }

    [Theory]
    [InlineData(PublicationStage.Draft, FindingSeverity.Warning)]
    [InlineData(PublicationStage.Test, FindingSeverity.Error)]
    [InlineData(PublicationStage.Publish, FindingSeverity.Error)]
    public void A_capability_the_workspace_lacks_warns_in_a_draft_and_refuses_later(PublicationStage stage, FindingSeverity severity)
    {
        var findings = Findings(stage, workspace: new HashSet<string> { NodeCapabilities.Context });

        findings.Single(f => f.Code == "CNV-302").Severity.Should().Be(severity);
        findings.Single(f => f.Code == "CNV-302").Arguments["workspace"].Should().Be("true");
    }
}

/// <summary>The golden documents of <c>tests/fixtures/canvases</c> have the findings committed beside them (T5.5): passes 1 to 4 against Studio's
/// own catalogue, with every capability.</summary>
public sealed class GoldenFindingsTests
{
    private static readonly string Folder = ValidatorParityTests.Source("tests", "fixtures", "canvases");

    public static TheoryData<string> Names => [.. Directory.GetFiles(Folder, "*.json")
        .Select(Path.GetFileName).Where(n => !n!.Contains(".canonical.", StringComparison.Ordinal) && !n.Contains(".findings.", StringComparison.Ordinal) && !n.Contains(".plan.", StringComparison.Ordinal) && !n.Contains(".templates.", StringComparison.Ordinal))
        .Select(n => n![..^".json".Length]).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Names))]
    public void A_golden_documents_findings_are_the_committed_ones(string name)
    {
        var report = new CanvasValidator().Validate(JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, name + ".json"))), new ValidationContext
        {
            Nodes = NodeCatalogue.From([BuiltInNodes.Instance]),
            Capabilities = new HashSet<string> { NodeCapabilities.Context, NodeCapabilities.Sandbox, NodeCapabilities.Memory },
        }, ValidationPasses.ClientSide);
        var text = new StringBuilder();
        foreach (var f in report.Findings)
        {
            text.Append(CultureInfo.InvariantCulture, $"{f.Code} {f.Severity.ToString().ToLowerInvariant()} {f.NodeId ?? "-"} {f.Pointer}\n");
        }

        var path = Path.Combine(Folder, name + ".findings.txt");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(path, text.ToString());
        }

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(text.ToString());
    }
}

/// <summary>STU-PERF-2: a flow of 200 nodes validates within 300 ms at the 95th percentile, and one of 1,000 within a second, against the baseline
/// recorded in <c>tests/fixtures/benchmarks/stu-perf-2.json</c>.</summary>
public sealed class ValidatorBenchmark
{
    private static JsonObject Flow(int count)
    {
        var nodes = new JsonArray { new JsonObject { ["id"] = "begin", ["type"] = "begin", ["config"] = new JsonObject { ["mode"] = "task" } } };
        var edges = new JsonArray();
        for (var i = 1; i < count; i++)
        {
            var previous = i == 1 ? "begin" : $"n{i - 1}";
            nodes.Add(new JsonObject
            {
                ["id"] = $"n{i}",
                ["type"] = i % 3 == 0 ? "agent" : "message",
                ["config"] = i % 3 == 0 ? new JsonObject { ["prompt"] = "{{begin.query}}" } : new JsonObject { ["text"] = i > 3 ? $"{{{{n{i - (i % 3)}.text}}}} and {{{{begin.query}}}}" : "hi" },
            });
            edges.Add(new JsonObject { ["from"] = previous, ["to"] = $"n{i}" });
        }

        return new JsonObject { ["schemaVersion"] = "2.0", ["kind"] = "flow", ["nodes"] = nodes, ["edges"] = edges };
    }

    private static TimeSpan P95(JsonObject document, int runs)
    {
        var context = new ValidationContext { Nodes = NodeCatalogue.From([BuiltInNodes.Instance]), Capabilities = new HashSet<string> { NodeCapabilities.Context, NodeCapabilities.Sandbox } };
        var validator = new CanvasValidator();
        validator.Validate(document, context); // warm
        var times = new List<TimeSpan>();
        for (var i = 0; i < runs; i++)
        {
            var watch = Stopwatch.StartNew();
            validator.Validate(document, context);
            times.Add(watch.Elapsed);
        }

        return times.Order().ElementAt((int)Math.Ceiling(runs * 0.95) - 1);
    }

    [Fact]
    public void A_flow_of_200_nodes_validates_within_300_ms_and_one_of_1000_within_a_second()
    {
        var small = P95(Flow(200), 40);
        var large = P95(Flow(1000), 10);

        var path = Path.Combine(ValidatorParityTests.Source("tests", "fixtures", "benchmarks"), "stu-perf-2.json");
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_UPDATE_BASELINE") == "1" || !File.Exists(path))
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new { requirement = "STU-PERF-2", nodes200P95Ms = Math.Round(small.TotalMilliseconds, 1), nodes1000P95Ms = Math.Round(large.TotalMilliseconds, 1), recorded = "T5.5" }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }

        var baseline = JsonNode.Parse(File.ReadAllText(path))!;
        small.Should().BeLessThan(TimeSpan.FromMilliseconds(300));
        large.Should().BeLessThan(TimeSpan.FromSeconds(1));
        small.TotalMilliseconds.Should().BeLessThan(Math.Max(baseline["nodes200P95Ms"]!.GetValue<double>() * 4, 50), "within four times the recorded baseline");
    }
}

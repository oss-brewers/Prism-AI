using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Nodes;
using Prism.Studio.Testing;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>Pass 2 for the kind <c>context</c> (<c>CNV-230</c> to <c>CNV-233</c>, written in T5.5) meeting the descriptors a bound Prism-RAG makes
/// (T10.2): for each code a document that raises exactly it and a neighbour that does not, every stage configured with what the binding offers. And
/// the configuration of a stage checked against the settings of the plugin it chooses, which Studio's own descriptors cannot know.</summary>
public sealed class ContextStructureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly IReadOnlySet<string> All = new HashSet<string> { NodeCapabilities.Context, NodeCapabilities.Memory };

    private static ContextComponent Plugin(string id, string schema) => new(id, id) { SettingsSchema = JsonElement.Parse(schema) };

    private static readonly ContextCatalogue Offered = new()
    {
        Parsers = [Plugin("parsing.pdf", """{"type":"object","properties":{"mode":{"type":"string","enum":["plain","layout"]}}}""")],
        Chunkers = [Plugin("token", """{"type":"object","properties":{"chunkSize":{"type":"integer","minimum":16,"maximum":8192}}}"""),
            Plugin("title", """{"type":"object","properties":{"level":{"type":"integer","minimum":1,"maximum":6}}}""")],
        Enrichers = [Plugin("keywords", """{"type":"object","properties":{"topN":{"type":"integer"}}}""")],
        Compilers = [Plugin("compilation.tree", """{"type":"object"}""")],
        Functions = [Plugin("dates.normalise", """{"type":"string"}""")],
        Strategies = [Plugin("hybrid", """{"type":"object","properties":{"vectorWeight":{"type":"number","minimum":0,"maximum":1}}}""")],
        ETag = "\"recorded\"",
    };

    private static async Task<NodeCatalogue> BoundAsync()
    {
        var plane = new FakeContextPlane { Catalogue = Offered }.Bind(ContextRig.Acme, "main");
        return await new ContextNodeCatalogueProvider(new NodeCatalogueProvider([BuiltInNodes.Instance]), plane).CatalogueForAsync(ContextRig.Ana, "main", Ct);
    }

    private const string Dataset = """{"id":"ds","type":"dataset","config":{"dataset":"contracts","embedding":"default:embedding"}}""";
    private const string Parse = """{"id":"p","type":"parse","config":{"parser":"parsing.pdf","parsing.pdf":{"mode":"layout"}}}""";
    private const string Chunk = """{"id":"c","type":"chunk","config":{"chunker":"title","title":{"level":2}}}""";
    private const string Enrich = """{"id":"e","type":"enrich","config":{"enricher":"keywords","keywords":{"topN":6}}}""";
    private const string Index = """{"id":"i","type":"index"}""";
    private const string Strategy = """{"id":"s","type":"strategy","config":{"strategy":"hybrid","hybrid":{"vectorWeight":0.7}}}""";

    private static string Layer(string nodes, string edges) =>
        "{\"schemaVersion\":\"2.0\",\"kind\":\"context\",\"settings\":{\"binding\":\"main\"},\"variables\":{},\"nodes\":[" + nodes + "],\"edges\":" + edges + "}";

    private static string Chain(params string[] ids) => "[" + string.Join(",", ids.Zip(ids.Skip(1)).Select(p => "{\"from\":\"" + p.First + "\",\"to\":\"" + p.Second + "\"}")) + "]";

    private static string Route(string id, string? match) =>
        "{\"id\":\"" + id + "\",\"type\":\"route\"" + (match is null ? string.Empty : ",\"config\":{\"match\":" + match + "}") + "}";

    private static string Stages(string suffix) =>
        string.Join(",", Parse.Replace("\"p\"", "\"p" + suffix + "\"", StringComparison.Ordinal), Chunk.Replace("\"c\"", "\"c" + suffix + "\"", StringComparison.Ordinal),
            Index.Replace("\"i\"", "\"i" + suffix + "\"", StringComparison.Ordinal));

    // A literal condition: a reference to the document a route reads is the context compiler's (T10.3), and is CNV-411 until then.
    private const string Pdf = """{"all":[{"left":"{{item.mediaType}}","operator":"equals","right":"application/pdf"}]}""";

    private static string TwoRoutes(string? first, string? second) =>
        Layer(string.Join(",", Dataset, Route("r1", first), Stages("1"), Route("r2", second), Stages("2")),
            Chain("ds", "r1", "p1", "c1", "i1")[..^1] + "," + Chain("ds", "r2", "p2", "c2", "i2")[1..]);

    public static TheoryData<string, string, string> Cases => new()
    {
        // CNV-230: an edge from the ingestion lane to the retrieval lane.
        { "CNV-230", Layer(string.Join(",", Dataset, Parse, Chunk, Index, Strategy), Chain("ds", "p", "c", "i", "s")), Layer(string.Join(",", Dataset, Parse, Chunk, Index, Strategy), Chain("ds", "p", "c", "i")) },

        // CNV-231: chunk before parse; then the fixed order, with enrich between chunk and index.
        { "CNV-231", Layer(string.Join(",", Dataset, Parse, Chunk, Index), Chain("ds", "c", "p", "i")), Layer(string.Join(",", Dataset, Parse, Chunk, Enrich, Index), Chain("ds", "p", "c", "e", "i")) },

        // CNV-232: two routes of a dataset without a condition; then one, last.
        { "CNV-232", TwoRoutes(null, null), TwoRoutes(Pdf, null) },

        // CNV-233: a layer without a dataset; then one that every route starts at.
        { "CNV-233", Layer(Strategy, "[]"), TwoRoutes(Pdf, null) },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Each_structural_code_meets_the_bound_descriptors(string code, string document, string neighbour)
    {
        var nodes = await BoundAsync();
        var context = new ValidationContext { Nodes = nodes, Capabilities = All };

        var raised = new CanvasValidator().Validate(JsonNode.Parse(document), context).Findings;
        var quiet = new CanvasValidator().Validate(JsonNode.Parse(neighbour), context).Findings;

        raised.Select(f => f.Code).Distinct().Should().Equal([code], string.Join("; ", raised.Select(f => $"{f.Code} {f.NodeId} {f.Pointer}")));
        quiet.Should().BeEmpty(string.Join("; ", quiet.Select(f => $"{f.Code} {f.NodeId} {f.Pointer}")));
    }

    [Fact]
    public async Task A_stages_settings_are_checked_against_the_plugin_it_chooses()
    {
        var bound = await BoundAsync();
        var tooDeep = Layer(string.Join(",", Dataset, Parse, Chunk.Replace("\"level\":2", "\"level\":9", StringComparison.Ordinal), Index), Chain("ds", "p", "c", "i"));

        var findings = new CanvasValidator().Validate(JsonNode.Parse(tooDeep), new ValidationContext { Nodes = bound, Capabilities = All }).Findings;
        findings.Should().ContainSingle().Which.Should().Match<Finding>(f => f.Code == "CNV-303" && f.NodeId == "c" && f.Pointer == "/nodes/2/config/title/level");

        new CanvasValidator().Validate(JsonNode.Parse(tooDeep), new ValidationContext { Nodes = NodeCatalogue.From([BuiltInNodes.Instance]), Capabilities = All }).Findings
            .Should().BeEmpty("Studio's own descriptors know no chunker's settings");
    }
}

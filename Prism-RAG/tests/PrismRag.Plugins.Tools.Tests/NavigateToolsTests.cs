using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.AI.Agents;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>A navigation service of a test: the routing and structure it is given, and the requests it was asked.</summary>
internal sealed class FakeNavigation : INavigationService
{
    public IList<NavigatedDocument> Routed { get; } = new List<NavigatedDocument>();

    public DocumentStructure? Structure { get; set; }

    public IList<string?> Queries { get; } = new List<string?>();

    public Task<bool> HasArtifactsAsync(IReadOnlyList<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult(Routed.Count > 0 || Structure is not null);

    public Task<IReadOnlyList<NavigatedDocument>> RouteAsync(IReadOnlyList<DatasetId> datasets, string query, int limit, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Task.FromResult<IReadOnlyList<NavigatedDocument>>([.. Routed.Take(limit)]);
    }

    public Task<DocumentStructure?> StructureAsync(IReadOnlyList<DatasetId> datasets, DocumentId document, string? query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Task.FromResult(Structure?.Document == document ? Structure : null);
    }

    public Task<IReadOnlyList<string>> SectionOfAsync(DatasetId dataset, DocumentId document, string chunkId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<IReadOnlyList<GraphNeighbourhood>> NeighboursAsync(IReadOnlyList<DatasetId> datasets, string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<GraphNeighbourhood>>([]);
}

[Trait("Category", "Unit")]
public sealed class NavigateToolsTests
{
    private readonly DatasetId _dataset = DatasetId.New();
    private readonly DocumentId _contract = DocumentId.New();
    private readonly FakeChunkReader _reader = new();
    private readonly FakeNavigation _navigation = new();
    private readonly RunSourceCollector _sources = new();
    private readonly AgenticHandles _handles = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private AgenticToolsetRequest Request(bool hasArtifacts = true, IReadOnlyList<DocumentId>? documents = null) =>
        new([_dataset], _sources) { Handles = _handles, HasArtifacts = hasArtifacts, Documents = documents };

    private Dictionary<string, AIFunction> Tools() =>
        new NavigationTools(_reader, [_navigation]).Create(Request()).OfType<AIFunction>().ToDictionary(tool => tool.Name);

    private static async Task<string> CallAsync(AIFunction tool, object arguments) =>
        (string)(await tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone())), Cancellation))!;

    [Fact]
    public async Task The_tree__routes_a_question_to_documents_shown_by_handle_with_their_outlines()
    {
        _navigation.Routed.Add(new NavigatedDocument(_dataset, _contract, "Contract 2025.pdf", ["Warranty", "Refunds"], 0.5));
        var tools = Tools();

        var routed = await CallAsync(tools[NavigationTools.Tree], new { query = "warranty" });
        var empty = await CallAsync(tools[NavigationTools.Tree], new { query = " " });
        _navigation.Routed.Clear();
        var none = await CallAsync(tools[NavigationTools.Tree], new { query = "recipes" });

        routed.Should().Be("[d1] Contract 2025.pdf — Warranty; Refunds");
        routed.Should().NotContain(_contract.ToString());
        _handles.Find("d1").Should().Be(_contract);
        empty.Should().Be("Give a query.");
        none.Should().Be("No document's outline matches.");
    }

    [Fact]
    public async Task The_structure__shows_the_outline__and_registers_each_claim_s_chunk_under_its_ref()
    {
        _reader.Hits.Add(FakeChunkReader.Hit("c2", "The parts are warranted for two years.", _contract, 1));
        _navigation.Structure = new DocumentStructure(_dataset, _contract,
            [new StructureSection("Document", 0, "1-9", ["c1", "c2"]), new StructureSection("Warranty", 1, "2-4", ["c2"])],
            [new ClaimLine("The warranty lasts two years.", "warranted for two years", "c2"), new ClaimLine("Unreadable.", "x", "missing")]);
        var handle = _handles.Of(_contract, "Contract 2025.pdf");
        var tools = Tools();

        var structure = await CallAsync(tools[NavigationTools.Structure], new { doc_id = handle, query = "warranty" });
        var unknown = await CallAsync(tools[NavigationTools.Structure], new { doc_id = "d9" });

        structure.Should().Be("Outline:\n- Document (p. 1-9)\n  - Warranty (p. 2-4)\nClaims:\nThe warranty lasts two years. | Evidence: \"warranted for two years\" [d1] ref=1");
        _sources.Sources.Should().ContainSingle().Which.ChunkId.Should().Be("c2");
        _navigation.Queries.Should().Equal("warranty");
        unknown.Should().Contain("There is no document d9");
    }

    [Fact]
    public async Task A_document_without_structure_or_claims__and_one_outside_the_scope__are_said_so()
    {
        var other = DocumentId.New();
        var handle = _handles.Of(_contract);
        var outside = _handles.Of(other);
        var tools = Tools();

        var none = await CallAsync(tools[NavigationTools.Structure], new { doc_id = handle });
        _navigation.Structure = new DocumentStructure(_dataset, _contract, [new StructureSection("Document", 0, null, [])], []);
        var noClaims = await CallAsync(tools[NavigationTools.Structure], new { doc_id = handle, query = "refunds" });
        var noClaimsAtAll = await CallAsync(tools[NavigationTools.Structure], new { doc_id = handle });
        var confined = await CallAsync(new NavigationTools(_reader, [_navigation]).Create(Request(documents: [_contract])).OfType<AIFunction>().Single(tool => tool.Name == NavigationTools.Structure), new { doc_id = outside });

        none.Should().Be("The document has no compiled outline.");
        noClaims.Should().EndWith("No claim matches.");
        noClaimsAtAll.Should().EndWith("No claims.");
        confined.Should().Contain("There is no document");
    }

    [Fact]
    public async Task Without_artifacts_or_the_compilation_module__the_tools_are_absent()
    {
        var builder = new AgenticToolsetBuilder(_reader, [new NavigationTools(_reader, [_navigation])]);

        var without = await builder.BuildAsync(Request(hasArtifacts: false), Cancellation);
        var with = await builder.BuildAsync(Request(), Cancellation);

        without.Select(tool => tool.Name).Should().NotContain([NavigationTools.Tree, NavigationTools.Structure]);
        with.Select(tool => tool.Name).Should().Contain([NavigationTools.Tree, NavigationTools.Structure]);
        new NavigationTools(_reader, []).Create(Request()).Should().BeEmpty("a platform without the Compilation module has no navigation");
    }
}

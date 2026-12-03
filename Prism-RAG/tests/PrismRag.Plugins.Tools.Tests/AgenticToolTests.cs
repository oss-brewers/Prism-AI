using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>A chunk reader that answers with the hits given and records what it was asked.</summary>
public sealed class FakeChunkReader : IChunkReader
{
    public ChunkSearchModes Modes { get; set; } = ChunkSearchModes.Keyword | ChunkSearchModes.Semantic;

    public IList<ChunkHit> Hits { get; } = new List<ChunkHit>();

    public IList<(string Call, ChunkScope Scope, string? Query)> Calls { get; } = new List<(string Call, ChunkScope Scope, string? Query)>();

    public Error? Failure { get; set; }

    public static ChunkHit Hit(string id, string text, DocumentId document, int ordinal = 0, double score = 0.5, string name = "Handbook.pdf") =>
        new(new RankedChunk(id, "text", text, null, document, name, DatasetId.New(), [ordinal + 1], null, null, [], null, null, score, 0, 0, 0), ordinal, text);

    public Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken) => Answer("grep", scope, pattern);

    public Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => Answer("keyword", scope, query);

    public Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken) => Answer("semantic", scope, query);

    public Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken)
    {
        Calls.Add(("list", scope, string.Join(",", chunks) + $"±{neighbours}"));
        return Task.FromResult(Failure is { } failure ? Result.Failure<ChunkListing>(failure) : Result.Success(new ChunkListing(document, "Handbook.pdf", 40, [.. Hits.Where(hit => hit.Chunk.Document == document)])));
    }

    public Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken)
    {
        Calls.Add(("metadata", scope, $"{string.Join(",", conditions.Select(condition => $"{condition.Key}{condition.Operator}{condition.Value}"))} {logic}"));
        return Task.FromResult(Failure is { } failure
            ? Result.Failure<IReadOnlyList<DocumentMatch>>(failure)
            : Result.Success<IReadOnlyList<DocumentMatch>>([.. Hits.Select(hit => hit.Chunk.Document).Distinct().Select(document => new DocumentMatch(document, "Handbook.pdf", 2))]));
    }

    private Task<Result<IReadOnlyList<ChunkHit>>> Answer(string call, ChunkScope scope, string query)
    {
        Calls.Add((call, scope, query));
        return Task.FromResult(Failure is { } failure ? Result.Failure<IReadOnlyList<ChunkHit>>(failure) : Result.Success<IReadOnlyList<ChunkHit>>([.. Hits]));
    }
}

/// <summary>The agentic tools' arguments, results and references (WP-7.1, design document 06, section 14.1).</summary>
[Trait("Category", "Unit")]
public sealed class AgenticToolTests
{
    private readonly DatasetId _dataset = DatasetId.New();
    private readonly DocumentId _document = DocumentId.New();
    private readonly FakeChunkReader _reader = new();
    private readonly RunSourceCollector _sources = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private Dictionary<string, AIFunction> Tools(IReadOnlyList<DocumentId>? documents = null) =>
        new AgenticTools(_reader, [_dataset], documents, _sources, new AgenticHandles()).Create().ToDictionary(tool => tool.Name);

    private static async Task<string> CallAsync(AIFunction tool, object arguments) =>
        (string)(await tool.InvokeAsync(new AIFunctionArguments(JsonSerializer.SerializeToElement(arguments).EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone())), Cancellation))!;

    [Fact]
    public async Task Grep__registers_each_passage__and_shows_it_under_its_ref_without_internal_ids()
    {
        _reader.Hits.Add(FakeChunkReader.Hit("chunk-a", "Invoice INV-001 was paid.", _document, 3));
        var tools = Tools();

        var result = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "inv-\\d+" });
        var again = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "paid" });

        result.Should().Contain("[ref=1] Handbook.pdf · doc d1 · p. 4 · chunk 4").And.Contain("Invoice INV-001 was paid.");
        result.Should().NotContain("chunk-a").And.NotContain(_document.ToString()).And.NotContain(_dataset.ToString());
        again.Should().Contain("[ref=1]", "the same passage keeps its number");
        _sources.Sources.Should().ContainSingle().Which.ChunkId.Should().Be("chunk-a");
        _reader.Calls[0].Scope.Datasets.Should().Equal(_dataset);
    }

    [Fact]
    public async Task An_invalid_regular_expression__is_explained__not_thrown()
    {
        _reader.Failure = Error.Validation(RetrievalErrors.InvalidPattern, "The pattern is not a regular expression: unterminated (.");

        var result = await CallAsync(Tools()[AgenticToolNames.Grep], new { pattern = "(" });
        var empty = await CallAsync(Tools()[AgenticToolNames.Grep], new { pattern = " " });

        result.Should().Contain("not a regular expression").And.Contain("escaping");
        empty.Should().Contain("Give a regular expression");
    }

    [Theory]
    [InlineData(AgenticToolNames.Keyword)]
    [InlineData(AgenticToolNames.Semantic)]
    public async Task Ranked_searches__take_one_to_five_queries__and_merge_them_best_first(string tool)
    {
        _reader.Hits.Add(FakeChunkReader.Hit("low", "Low.", _document, 0, 0.2));
        _reader.Hits.Add(FakeChunkReader.Hit("high", "High.", _document, 1, 0.9));
        var tools = Tools();

        var none = await CallAsync(tools[tool], new { queries = Array.Empty<string>() });
        var six = await CallAsync(tools[tool], new { queries = new[] { "a", "b", "c", "d", "e", "f" } });
        var two = await CallAsync(tools[tool], new { queries = new[] { "leave", "holiday" } });

        none.Should().Contain("one to 5 queries");
        six.Should().Contain("one to 5 queries");
        _reader.Calls.Select(call => call.Query).Should().Equal("leave", "holiday");
        two.Should().StartWith("2 passages");
        two.IndexOf("High.", StringComparison.Ordinal).Should().BeLessThan(two.IndexOf("Low.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_ranked_search_the_store_cannot_run__says_so()
    {
        _reader.Modes = ChunkSearchModes.None;

        var result = await CallAsync(Tools()[AgenticToolNames.Semantic], new { queries = new[] { "leave" } });

        result.Should().Contain("not available");
        _reader.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Doc_scope__takes_handles_a_search_gave__and_refuses_others()
    {
        _reader.Hits.Add(FakeChunkReader.Hit("a", "Leave.", _document));
        var tools = Tools();
        await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave" });

        var scoped = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave", doc_scope = new[] { "d1" } });
        var unknown = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave", doc_scope = new[] { "d9" } });
        _reader.Failure = Error.NotFound(RetrievalErrors.DocumentNotFound, "No.");
        var refused = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave", doc_scope = new[] { "d1" } });

        scoped.Should().Contain("[ref=1]");
        _reader.Calls[1].Scope.Documents.Should().Equal(_document);
        unknown.Should().Contain("There is no document d9");
        refused.Should().Contain("not one this search may read");
    }

    [Fact]
    public async Task Doc_scope__outside_the_documents_the_tools_are_confined_to__is_refused()
    {
        var other = DocumentId.New();
        _reader.Hits.Add(FakeChunkReader.Hit("a", "Leave.", other));
        var tools = Tools([_document]);
        await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave" });

        var refused = await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "leave", doc_scope = new[] { "d1" } });

        refused.Should().Contain("outside the documents");
        _reader.Calls[0].Scope.Documents.Should().Equal(_document);
    }

    [Fact]
    public async Task List_chunks__takes_one_to_twenty_refs_of_its_document__and_registers_what_it_reads()
    {
        var other = DocumentId.New();
        _reader.Hits.Add(FakeChunkReader.Hit("c4", "Part four.", _document, 4));
        _reader.Hits.Add(FakeChunkReader.Hit("x1", "Elsewhere.", other, 1));
        var tools = Tools();
        await CallAsync(tools[AgenticToolNames.Grep], new { pattern = "." });
        _reader.Hits.Insert(0, FakeChunkReader.Hit("c3", "Part three.", _document, 3));

        var listed = await CallAsync(tools[AgenticToolNames.List], new { doc_id = "d1", chunk_ids = new[] { "ref=1", "[2]", "99" }, number_neighbors = 9 });
        var none = await CallAsync(tools[AgenticToolNames.List], new { doc_id = "d1", chunk_ids = Array.Empty<string>() });
        var many = await CallAsync(tools[AgenticToolNames.List], new { doc_id = "d1", chunk_ids = Enumerable.Range(1, 21).Select(number => number.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray() });
        var unknown = await CallAsync(tools[AgenticToolNames.List], new { doc_id = "d7", chunk_ids = new[] { "1" } });

        _reader.Calls.Last(call => call.Call == "list").Query.Should().Be("c4±5", "ref 2 is of another document and the neighbours are capped at five");
        listed.Should().Contain("doc_chunks_total 40").And.Contain("[ref=3] Handbook.pdf · doc d1 · p. 4 · chunk 4").And.Contain("[ref=1]");
        listed.Should().Contain("Ref 2 is a passage of another document").And.Contain("No passage has ref 99");
        none.Should().Contain("one to 20");
        many.Should().Contain("one to 20");
        unknown.Should().Contain("There is no document d7");
        _sources.Sources.Select(source => source.ChunkId).Should().Contain("c3");
    }

    [Fact]
    public async Task Search_metadata__names_documents_by_handle__and_needs_a_condition()
    {
        _reader.Hits.Add(FakeChunkReader.Hit("a", "Leave.", _document));
        var tools = Tools();

        var found = await CallAsync(tools[AgenticToolNames.Metadata], new { conditions = new[] { new { key = "year", @operator = "=", value = 2025 } }, logic = "or" });
        var none = await CallAsync(tools[AgenticToolNames.Metadata], new { conditions = Array.Empty<object>() });

        found.Should().Contain("doc d1: Handbook.pdf");
        _reader.Calls[0].Query.Should().Be("year=2025 or");
        none.Should().Contain("at least one condition");
    }

    [Fact]
    public async Task Think__changes_nothing()
    {
        (await CallAsync(Tools()[AgenticToolNames.Think], new { thought = "Search the leave policy first." })).Should().Be("Noted.");
        _reader.Calls.Should().BeEmpty();
    }

    [Fact]
    public void Every_tool__has_its_schema_and_a_description()
    {
        foreach (var tool in Tools().Values)
        {
            tool.JsonSchema.GetProperty("type").GetString().Should().Be("object");
            tool.Description.Should().NotBeNullOrWhiteSpace();
        }

        Tools()[AgenticToolNames.Keyword].JsonSchema.GetProperty("properties").GetProperty("queries").GetProperty("maxItems").GetInt32().Should().Be(5);
        Tools()[AgenticToolNames.List].JsonSchema.GetProperty("properties").GetProperty("chunk_ids").GetProperty("maxItems").GetInt32().Should().Be(20);
    }
}

/// <summary><c>run_script</c>: calculations that cannot reach the host, the network or the documents (WP-7.1).</summary>
[Trait("Category", "Unit")]
[Trait("Category", "Security")]
public sealed class RunScriptToolTests
{
    private static string Run(string code) => RunScriptTool.Run(code, TestContext.Current.CancellationToken);

    [Fact]
    public void Arithmetic_and_JSON__work__and_print()
    {
        var result = Run("""
            const rows = JSON.parse('[{"a":2},{"a":3}]');
            console.log('sum', rows.reduce((s, r) => s + r.a, 0));
            ({ total: 5 * 1.2 })
            """);

        result.Should().Be("sum 5\n=> {\"total\":6}");
    }

    [Theory]
    [InlineData("typeof require")]
    [InlineData("typeof fetch")]
    [InlineData("typeof process")]
    [InlineData("typeof System")]
    [InlineData("typeof importNamespace")]
    [InlineData("typeof XMLHttpRequest")]
    public void No_host_object_or_network__is_reachable(string probe) =>
        Run(probe).Should().Be("=> undefined");

    [Fact]
    public void An_endless_loop__is_stopped()
    {
        var result = Run("while (true) { }");

        result.Should().Contain("was stopped");
    }

    [Fact]
    public void Memory_beyond_the_cap__is_stopped()
    {
        var result = Run("const parts = []; for (let i = 0; i < 1e7; i++) { parts.push('x'.repeat(1000)); }");

        result.Should().Contain("was stopped");
    }

    [Fact]
    public void Output__is_captured__and_cut_at_its_limit()
    {
        var result = Run("for (let i = 0; i < 2000; i++) { console.log('line ' + i); }");

        result.Should().StartWith("line 0\nline 1\n").And.EndWith("…(output cut)");
        result.Length.Should().BeLessThan(RunScriptTool.MaximumOutput + 40);
    }

    [Fact]
    public void A_script_that_throws_or_does_not_parse__says_why()
    {
        Run("throw new Error('no data')").Should().Contain("The script threw").And.Contain("no data");
        Run("let = ;").Should().Contain("The script threw").And.Contain("Unexpected");
        Run(" ").Should().Be("Give a script to run.");
        Run("1;").Should().Be("=> 1");
        Run("let unused = 1;").Should().Be("The script printed nothing.");
    }
}

/// <summary>Which tools an agentic retrieval is given (WP-7.1).</summary>
[Trait("Category", "Unit")]
public sealed class AgenticToolsetBuilderTests
{
    private static async Task<IReadOnlyList<string>> NamesAsync(FakeChunkReader reader, AgenticToolsetRequest request, params IAgenticNavigationTools[] navigation) =>
        [.. (await new AgenticToolsetBuilder(reader, navigation).BuildAsync(request, TestContext.Current.CancellationToken)).Select(tool => tool.Name)];

    private static AgenticToolsetRequest Request() => new([DatasetId.New()], new RunSourceCollector());

    [Fact]
    public async Task The_keyword_and_semantic_searches__come_with_the_stores_capabilities()
    {
        var all = await NamesAsync(new FakeChunkReader(), Request());
        var keywordOnly = await NamesAsync(new FakeChunkReader { Modes = ChunkSearchModes.Keyword }, Request());
        var neither = await NamesAsync(new FakeChunkReader { Modes = ChunkSearchModes.None }, Request());

        all.Should().Equal(AgenticToolNames.Grep, AgenticToolNames.Keyword, AgenticToolNames.Semantic, AgenticToolNames.Metadata, AgenticToolNames.List, AgenticToolNames.Think, AgenticToolNames.Script);
        keywordOnly.Should().Contain(AgenticToolNames.Keyword).And.NotContain(AgenticToolNames.Semantic);
        neither.Should().NotContain(AgenticToolNames.Keyword).And.NotContain(AgenticToolNames.Semantic).And.Contain(AgenticToolNames.Grep);
    }

    [Fact]
    public async Task Navigation_tools__come_only_with_artifacts__and_web_search_only_when_enabled()
    {
        var navigation = new Navigation();
        var web = AIFunctionFactory.Create(() => "results", "web_search");

        var plain = await NamesAsync(new FakeChunkReader(), Request(), navigation);
        var compiled = await NamesAsync(new FakeChunkReader(), Request() with { HasArtifacts = true }, navigation);
        var withWeb = await NamesAsync(new FakeChunkReader(), Request() with { WebSearch = web }, navigation);

        plain.Should().NotContain("navigate_tree").And.NotContain("web_search");
        compiled.Should().Contain("navigate_tree");
        withWeb.Should().Contain("web_search");
    }

    private sealed class Navigation : IAgenticNavigationTools
    {
        public IReadOnlyList<AITool> Create(AgenticToolsetRequest request) => [AIFunctionFactory.Create(() => "tree", "navigate_tree")];
    }
}

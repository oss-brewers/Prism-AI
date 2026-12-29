using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Functions;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Functions;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Retrieval.Tests;

/// <summary>Narrowing a retrieval template by a request (C5.1, <c>RetrievalResolutionTests</c>; L08, section 1.1).</summary>
[Trait("Category", "Unit")]
public sealed class RetrievalResolutionTests
{
    private static readonly RetrievalSettings _template = RetrievalSettings.Default with { TopN = 6, RerankCandidates = 32, SimilarityThreshold = 0.3, Kinds = ["text", "table"], KeywordAnalysis = true, CrossLanguages = ["de", "fr"] };

    private static string Setting(Error error) => (string)error.Metadata["setting"]!;

    [Fact]
    public void A_request_that_gives_nothing__takes_the_template_s_settings()
    {
        RetrievalResolution.Narrow(_template, null).Value.Should().Be(_template);
        RetrievalResolution.Narrow(_template, RetrievalSettings.Default).Value.Should().Be(_template, "a setting equal to its default is not given");
    }

    [Fact]
    public void Each_kind_of_narrowing__is_accepted()
    {
        var narrowed = RetrievalResolution.Narrow(_template, RetrievalSettings.Default with
        {
            TopN = 3,
            RerankCandidates = 16,
            SimilarityThreshold = 0.5,
            Kinds = ["text"],
            KeywordAnalysis = false,
            CrossLanguages = ["de"],
            ExpandParents = false,
            Highlight = false,
            MetadataFilter = new MetadataFilterSettings("manual", [new MetadataCondition("year", "=", JsonSerializer.SerializeToElement(2026))]),
        }).Value;

        (narrowed.TopN, narrowed.RerankCandidates, narrowed.SimilarityThreshold).Should().Be((3, 16, 0.5));
        narrowed.Kinds.Should().Equal("text");
        narrowed.CrossLanguages.Should().Equal("de");
        (narrowed.ExpandParents, narrowed.Highlight).Should().Be((false, false));
        narrowed.MetadataFilter!.Conditions.Should().ContainSingle();
        narrowed.KeywordAnalysis.Should().BeTrue("false is the default, so the request did not give it");
    }

    [Theory]
    [InlineData("topN")]
    [InlineData("rerankCandidates")]
    [InlineData("similarityThreshold")]
    [InlineData("kinds")]
    [InlineData("multiTurn")]
    [InlineData("crossLanguages")]
    [InlineData("rerankModel")]
    [InlineData("fusion")]
    [InlineData("keywordWeight")]
    public void Each_widening__is_refused_with_the_setting_named(string setting)
    {
        var request = setting switch
        {
            "topN" => RetrievalSettings.Default with { TopN = 7, RerankCandidates = 32 },
            "rerankCandidates" => RetrievalSettings.Default with { RerankCandidates = 40 },
            "similarityThreshold" => RetrievalSettings.Default with { SimilarityThreshold = 0.25 },
            "kinds" => RetrievalSettings.Default with { Kinds = ["qa"] },
            "multiTurn" => RetrievalSettings.Default with { MultiTurn = true },
            "crossLanguages" => RetrievalSettings.Default with { CrossLanguages = ["es"] },
            "rerankModel" => RetrievalSettings.Default with { RerankModel = "rerank@main@other" },
            "fusion" => RetrievalSettings.Default with { Fusion = "rrf" },
            _ => RetrievalSettings.Default with { KeywordWeight = 0.4 },
        };

        var result = RetrievalResolution.Narrow(_template, request);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(StrategyErrorCodes.TemplateWidened);
        Setting(result.Error).Should().Be(setting);
    }

    [Fact]
    public void A_template_document__is_read_with_its_strategy_section_limits_and_postprocess()
    {
        var body = RetrievalResolution.Read(JsonElement.Parse("""
            {"strategy":"corrective","datasets":["handbook"],"fallbackDatasets":["archive"],"settings":{"topN":4},
             "corrective":{"maxRounds":2},"answer":{"citations":{"markers":true}},"postprocess":["text.redact@1"],
             "limits":{"timeoutSeconds":20,"modelCalls":6,"tokens":5000}}
            """));

        (body.Strategy, body.Settings.TopN, body.TimeoutSeconds, body.ModelCalls, body.Tokens).Should().Be(("corrective", 4, 20, 6, 5000L));
        body.Datasets.Should().Equal("handbook");
        body.FallbackDatasets.Should().Equal("archive");
        body.StrategySettings.GetProperty("maxRounds").GetInt32().Should().Be(2);
        body.Postprocess.Should().Equal("text.redact@1");
        body.Answer.Should().NotBeNull();
    }
}

/// <summary>Strategies and the pipeline as a service (C5.1, <c>PipelineServiceTests</c>; L08, sections 1 and 2).</summary>
[Trait("Category", "Unit")]
public sealed class PipelineServiceTests
{
    private static readonly Seed[] _seeds =
    [
        new("leave", "Annual leave is twenty-five days a year."),
        new("carry", "Annual leave carried over is five days at most.", Kind: "table"),
        new("travel", "Travel is booked through the desk."),
    ];

    // A strategy whose work the test gives.
    private sealed class Scripted(string id, Func<StrategyContext, CancellationToken, Task<Result<RetrievalResponse>>> work) : IRetrievalStrategy
    {
        public StrategyDescriptor Descriptor { get; } = new(id, id);

        public Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken) => work(context, cancellationToken);
    }

    private static RetrievalHarness Harness(IRetrievalStrategy? strategy = null, ITemplateResolver? templates = null, IKnowledgeFunction? function = null) =>
        new(configure: services =>
        {
            if (strategy is not null)
            {
                services.AddSingleton(strategy);
            }

            if (templates is not null)
            {
                services.AddSingleton(templates);
            }

            if (function is not null)
            {
                services.AddSingleton(new FunctionInvoker(new FunctionCatalogue([function])));
            }
        });

    private static ITemplateResolver Template(string json) => new OneTemplate(new ResolvedTemplate(TemplateVersionId.New(), TemplateKind.Retrieval, "answers", 1, "abc", JsonElement.Parse(json)));

    // A template store of one retrieval template, which every reference resolves to.
    private sealed class OneTemplate(ResolvedTemplate template) : ITemplateResolver
    {
        public Task<Result<ResolvedTemplate>> ResolveAsync(TemplateKind kind, string reference, bool forNewPin, CancellationToken cancellationToken) =>
            Task.FromResult<Result<ResolvedTemplate>>(kind == TemplateKind.Retrieval ? template : Error.NotFound(TemplateErrorCodes.NotFound, "No such template."));

        public Task<Result<ResolvedTemplate>> GetAsync(TemplateVersionId id, CancellationToken cancellationToken) => Task.FromResult<Result<ResolvedTemplate>>(template);
    }

    private static Func<RetrievalRequest, RetrievalRequest> Open => request => request with { Settings = request.Settings with { SimilarityThreshold = 0 } };

    [Fact]
    public async Task A_request_without_a_template_or_a_strategy__is_answered_by_hybrid__with_its_identity_and_passage_handles()
    {
        using var harness = Harness();
        await harness.SeedAsync(_seeds);

        var response = (await harness.RetrieveAsync("annual leave", Open)).Value;

        response.Strategy.Should().Be("hybrid");
        response.Completeness.Should().Be(Completeness.Complete);
        response.Identity.Should().NotBeNull();
        response.Chunks.Should().NotBeEmpty().And.OnlyContain(chunk => !string.IsNullOrEmpty(chunk.Ref));
        response.Chunks.Select(chunk => chunk.Id).Should().Contain("leave");
    }

    [Fact]
    public async Task An_unknown_strategy__is_refused()
    {
        using var harness = Harness();

        var result = await harness.RetrieveAsync("annual leave", request => request with { Strategy = "telepathy" });

        result.Error.Code.Should().Be(StrategyErrorCodes.Unknown);
    }

    [Fact]
    public async Task A_strategy_cannot_add_a_dataset()
    {
        using var harness = Harness(new Scripted("widening", async (context, token) =>
        {
            var run = await context.Pipeline.RunAsync(new PipelineRequest("annual leave") { Datasets = [DatasetId.New()] }, token);
            return run.IsFailure ? run.Error : HybridStrategy.ToResponse(run.Value);
        }));
        await harness.SeedAsync(_seeds);

        var result = await harness.RetrieveAsync("annual leave", request => Open(request) with { Strategy = "widening" });

        result.IsFailure.Should().BeTrue();
        result.Error.Message.Should().Contain("subset");
    }

    [Fact]
    public async Task A_strategy_s_filter__only_narrows__and_the_runs_go_through_scope_access_and_the_generation_guard()
    {
        using var harness = Harness(new Scripted("narrowing", async (context, token) =>
        {
            var run = await context.Pipeline.RunAsync(new PipelineRequest("annual leave") { ExtraFilter = Filter.Eq(IndexFields.Kind, "table") }, token);
            return run.IsFailure ? run.Error : HybridStrategy.ToResponse(run.Value);
        }));
        await harness.SeedAsync(_seeds);

        var response = (await harness.RetrieveAsync("annual leave", request => Open(request) with { Strategy = "narrowing", IncludeTrace = true })).Value;

        response.Chunks.Select(chunk => chunk.Id).Should().Equal("carry");
        response.Strategy.Should().Be("narrowing");
        response.Trace!.Steps.Select(step => step.Order).Should().Contain([100, 150, 700]);
    }

    [Fact]
    public async Task A_template__gives_its_strategy_and_settings__a_request_narrows_them__and_a_widening_is_refused()
    {
        using var harness = Harness(templates: Template("""{"strategy":"hybrid","settings":{"topN":1,"similarityThreshold":0}}"""));
        await harness.SeedAsync(_seeds);

        var narrowed = await harness.RetrieveAsync("annual leave", request => request with { Template = "answers" });
        var widened = await harness.RetrieveAsync("annual leave", request => request with { Template = "answers", Settings = RetrievalSettings.Default with { TopN = 5 } });
        var otherStrategy = await harness.RetrieveAsync("annual leave", request => request with { Template = "answers", Strategy = "graph" });

        narrowed.Value.Chunks.Should().ContainSingle();
        widened.Error.Code.Should().Be(StrategyErrorCodes.TemplateWidened);
        widened.Error.Metadata["setting"].Should().Be("topN");
        otherStrategy.Error.Metadata["setting"].Should().Be("strategy");
    }

    [Fact]
    public async Task A_template_s_postprocess_functions__change_each_passage_s_text()
    {
        using var harness = Harness(templates: Template("""{"strategy":"hybrid","settings":{"similarityThreshold":0},"postprocess":["text.upper@1"]}"""), function: new Upper());
        await harness.SeedAsync(_seeds);

        var response = (await harness.RetrieveAsync("annual leave", request => request with { Template = "answers" })).Value;

        response.Chunks.Should().OnlyContain(chunk => string.Equals(chunk.Text, chunk.Text.ToUpperInvariant(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_model_call_past_the_budget__is_refused__and_the_strategy_answers_partial()
    {
        using var harness = Harness(new Scripted("thrifty", async (context, token) =>
        {
            var run = await context.Pipeline.RunAsync(new PipelineRequest("annual leave"), token);
            try
            {
                await context.Models.ChatAsync("thrifty.grade", null, token);
                return HybridStrategy.ToResponse(run.Value);
            }
            catch (StrategyBudgetExhaustedException)
            {
                return HybridStrategy.ToResponse(run.Value) with { Completeness = Completeness.StoppedAt("model-calls") };
            }
        }), Template("""{"strategy":"thrifty","settings":{"similarityThreshold":0},"limits":{"modelCalls":0}}"""));
        await harness.SeedAsync(_seeds);

        var response = (await harness.RetrieveAsync("annual leave", request => request with { Template = "answers" })).Value;

        response.Completeness.Should().Be(Completeness.StoppedAt("model-calls"));
        response.Chunks.Should().NotBeEmpty();
    }

    private sealed class Upper : IKnowledgeFunction
    {
        public FunctionDescriptor Descriptor { get; } = new("text.upper", 1)
        {
            Summary = "Upper case.",
            InputSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"value":{"type":"string"}}}"""),
            OutputSchema = JsonSchemaDocument.Parse("""{"type":"object"}"""),
        };

        public ValueTask<JsonNode?> InvokeAsync(JsonNode? input, FunctionContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<JsonNode?>(new JsonObject { ["value"] = input?["value"]?.GetValue<string>().ToUpperInvariant() });
    }
}

/// <summary><c>TCK-STRATEGY</c> on the built-in strategy (C5.1).</summary>
[Trait("Category", "Conformance")]
public sealed class HybridStrategyConformance
{
    [Fact]
    public async Task Hybrid__keeps_the_rules_of_the_pipeline_as_a_service()
    {
        var faults = await PrismRag.Conformance.StrategyKit.RunAsync(new HybridStrategy(), TestContext.Current.CancellationToken);

        faults.Should().BeEmpty();
    }
}

/// <summary>Entity records (C5.4) and community records (C5.6) in a search: left out unless named, and kept only for a caller who may read all they rest on.</summary>
[Trait("Category", "Unit")]
public sealed class EntityRecordSearchTests
{
    private sealed class Directory(params DocumentId[] unreadable) : PrismRag.Knowledge.Contracts.IDocumentAccessDirectory
    {
        public Task<IReadOnlySet<DocumentId>> UnreadableAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<DocumentId>>(documents.Where(unreadable.Contains).ToHashSet());
    }

    private static readonly DocumentId _open = DocumentId.New();

    private static readonly DocumentId _restricted = DocumentId.New();

    private static async Task<IReadOnlyList<string>> FoundAsync(IReadOnlyList<string>? kinds, params DocumentId[] unreadable)
    {
        using var harness = new RetrievalHarness(configure: services => services.AddScoped<PrismRag.Knowledge.Contracts.IDocumentAccessDirectory>(_ => new Directory(unreadable)));
        await harness.SeedAsync(
            new Seed("leave", "Annual leave for Acme staff is twenty-five days."),
            new Seed("acme", "Acme is the supplier of steel and annual leave rules.", Kind: "entity") { SourceDocuments = [_open] },
            new Seed("secret", "Acme secret project annual leave codename.", Kind: "entity") { SourceDocuments = [_open, _restricted] },
            new Seed("suppliers", "Acme and the other suppliers of annual leave rules.", Kind: "community") { SourceDocuments = [_open] },
            new Seed("projects", "Acme secret projects and annual leave.", Kind: "community") { SourceDocuments = [_restricted] },
            new Seed("wiki-leave", "Acme annual leave: the wiki page on how leave is taken.", Kind: "wiki") { SourceDocuments = [_open] },
            new Seed("wiki-secret", "Acme annual leave and the secret project, a wiki page.", Kind: "wiki") { SourceDocuments = [_open, _restricted] });
        var response = (await harness.RetrieveAsync("Acme annual leave", request => request with { Settings = request.Settings with { SimilarityThreshold = 0, Kinds = kinds } })).Value;
        return [.. response.Chunks.Select(chunk => chunk.Id)];
    }

    [Fact]
    public async Task A_search_that_names_no_kind__finds_no_entity_or_community_record()
    {
        (await FoundAsync(null)).Should().BeEquivalentTo("leave", "wiki-leave", "wiki-secret");
    }

    [Fact]
    public async Task Wiki_records__are_found_by_default__and_one_resting_on_a_document_the_caller_may_not_read_is_withheld_whole()
    {
        (await FoundAsync(["wiki"])).Should().BeEquivalentTo("wiki-leave", "wiki-secret");
        (await FoundAsync(null, _restricted)).Should().BeEquivalentTo("leave", "wiki-leave");
    }

    [Fact]
    public async Task A_search_of_entities__finds_them__and_leaves_out_one_resting_on_a_document_the_caller_may_not_read()
    {
        (await FoundAsync(["entity"])).Should().BeEquivalentTo("acme", "secret");
        (await FoundAsync(["entity"], _restricted)).Should().Equal("acme");
    }

    [Fact]
    public async Task Community_records__come_only_to_a_search_that_names_them__and_not_one_resting_on_a_document_the_caller_may_not_read()
    {
        (await FoundAsync(["text", "entity"])).Should().NotContain(["suppliers", "projects"]);
        (await FoundAsync(["community"])).Should().BeEquivalentTo("suppliers", "projects");
        (await FoundAsync(["community"], _restricted)).Should().Equal("suppliers");
    }
}

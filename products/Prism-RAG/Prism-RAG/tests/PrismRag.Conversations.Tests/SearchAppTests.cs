using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;

namespace PrismRag.Conversations.Tests;

/// <summary>A search app's settings (FR-SRCH-001, FR-SRCH-002), the checks of a search, and the parts of a search that need no model (WP-7.9).</summary>
[Trait("Category", "Unit")]
public sealed class SearchAppTests
{
    private const string Model = "gpt-4o-mini@main@openai";

    private static readonly DateTimeOffset _now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    private static readonly DatasetId _dataset = DatasetId.New();

    private static Result<SearchApp> Create(SearchAppRequest request) => SearchApp.Create(IdFactory.System.NewGuid(), WorkspaceId.New(), UserId.New(), request, _now);

    private static SearchAppRequest Valid(SearchFeatures? features = null) =>
        new("Handbook search") { Datasets = [_dataset, _dataset], ChatModel = Model, Features = features ?? new SearchFeatures(Summary: true, Related: true, MindMap: true) };

    private static IReadOnlyList<string> Fields(Error error) => [.. ((ValidationError)error).Errors.Keys];

    [Fact]
    public void A_valid_app__keeps_its_settings__its_datasets_once__and_is_private_and_closed()
    {
        var app = Create(Valid() with { Description = " The staff handbook. ", Temperature = 0.7, Retrieval = RetrievalSettings.Default with { TopN = 5 } }).Value;

        (app.Name, app.Description, app.ChatModel, app.Temperature, app.Retrieval.TopN).Should().Be(("Handbook search", "The staff handbook.", Model, 0.7, 5));
        app.Datasets.Should().Equal(_dataset);
        app.Features.Should().Be(new SearchFeatures(true, true, true));
        (app.SharingScope, app.IsPublic).Should().Be((SharingScope.Private, false));
        app.ToDto().SharingScope.Should().Be("private");
    }

    [Fact]
    public void Settings__are_checked__name__datasets__retrieval__temperature__model_and_sharing()
    {
        var failed = Create(new SearchAppRequest(" ")
        {
            Description = new string('d', 2001),
            Datasets = [],
            Retrieval = RetrievalSettings.Default with { SimilarityThreshold = 2 },
            Temperature = 3,
            ChatModel = "gpt",
            SharingScope = "public",
        });

        Fields(failed.Error).Should().BeEquivalentTo("name", "description", "datasets", "retrieval.similarityThreshold", "temperature", "chatModel", "sharingScope");
        failed.Error.Code.Should().Be(SearchAppErrors.Invalid);
        Fields(Create(Valid() with { Datasets = [default(DatasetId)] }).Error).Should().Equal("datasets");
        Fields(Create(Valid() with { Datasets = [.. Enumerable.Range(0, 33).Select(_ => DatasetId.New())] }).Error).Should().Equal("datasets");
    }

    [Fact]
    public void Settings_at_their_limits__are_accepted__and_each_setting_past_them_is_refused_with_why()
    {
        var most = Create(Valid() with
        {
            Name = new string('n', SearchApp.MaximumNameLength),
            Description = new string('d', SearchApp.MaximumDescriptionLength),
            Datasets = [.. Enumerable.Range(0, SearchApp.MaximumDatasets).Select(_ => DatasetId.New())],
            Temperature = 2,
        });
        var coldest = Create(Valid() with { Temperature = 0 });
        var failed = Create(new SearchAppRequest(new string('n', SearchApp.MaximumNameLength + 1))
        {
            Description = new string('d', SearchApp.MaximumDescriptionLength + 1),
            Datasets = [DatasetId.New(), default(DatasetId)],
            Retrieval = RetrievalSettings.Default with { SimilarityThreshold = -0.5 },
            Temperature = -0.1,
            ChatModel = "gpt",
            SharingScope = "public",
        });
        var unnamed = Create(Valid() with { Name = null! });

        most.IsSuccess.Should().BeTrue();
        most.Value.Datasets.Should().HaveCount(SearchApp.MaximumDatasets);
        coldest.Value.Temperature.Should().Be(0);
        var errors = ((ValidationError)failed.Error).Errors;
        errors["name"].Should().Equal("Give the search app a name of at most 128 characters.");
        errors["description"].Should().Equal("A description has at most 2000 characters.");
        errors["datasets"].Should().Equal("Name 1 to 32 datasets to search, none of them empty.");
        errors["retrieval.similarityThreshold"].Should().Equal("from 0 to 1.");
        errors["temperature"].Should().Equal("The temperature is from 0 to 2.");
        errors["chatModel"].Should().Equal("Write the model as model@instance@provider, such as gpt-4o-mini@main@openai.");
        errors["sharingScope"].Should().Equal("The sharing scope is private or workspace.");
        Fields(unnamed.Error).Should().Equal("name");
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Each_generated_feature__needs_a_chat_model(bool summary, bool related, bool mindMap)
    {
        var without = Create(Valid(new SearchFeatures(summary, related, mindMap)) with { ChatModel = " " });

        ((ValidationError)without.Error).Errors["chatModel"].Should().ContainSingle().Which.Should().Contain("name one");
        Create(Valid(new SearchFeatures()) with { ChatModel = null }).IsSuccess.Should().BeTrue("an app without features needs no model");
    }

    [Fact]
    public void Replacing__keeps_the_sharing_scope_left_out__and_publishing_opens_and_closes_it()
    {
        var app = Create(Valid() with { SharingScope = "workspace" }).Value;

        app.Replace(Valid() with { Name = "Renamed" }, _now.AddDays(1)).IsSuccess.Should().BeTrue();
        app.Publishing(true, _now.AddDays(2));

        (app.Name, app.SharingScope, app.IsPublic, app.UpdatedAt).Should().Be(("Renamed", SharingScope.Workspace, true, _now.AddDays(2)));
        app.Replace(new SearchAppRequest(""), _now).IsFailure.Should().BeTrue();
        app.Name.Should().Be("Renamed", "a refused replacement changes nothing");
    }

    [Fact]
    public void A_search__is_checked__and_its_features_are_those_asked_of_the_app_s__on_the_first_page_only()
    {
        var app = Create(Valid(new SearchFeatures(Summary: true, Related: false, MindMap: true))).Value;

        var plain = SearchService.Plan(app, new SearchQueryRequest(" leave ")).Value;
        var narrowed = SearchService.Plan(app, new SearchQueryRequest("leave") { Features = new SearchFeatures(Summary: true), Documents = [] }).Value;
        var second = SearchService.Plan(app, new SearchQueryRequest("leave") { Page = 2, PageSize = 3 }).Value;
        var refused = SearchService.Plan(app, new SearchQueryRequest(" ") { Page = 0, PageSize = 51, Features = new SearchFeatures(Related: true) });

        (plain.Query, plain.Page, plain.PageSize, plain.Features).Should().Be(("leave", 1, app.Retrieval.TopN, app.Features));
        (narrowed.Features, narrowed.Documents).Should().Be((new SearchFeatures(Summary: true), (IReadOnlyList<DocumentId>?)null));
        (second.Page, second.PageSize, second.Features.Any).Should().Be((2, 3, false));
        Fields(refused.Error).Should().BeEquivalentTo("query", "page", "pageSize", "features");
    }

    [Fact]
    public void A_search__may_be_as_long_and_its_page_as_large_or_small_as_their_limits__and_no_more__and_each_refusal_says_why()
    {
        var app = Create(Valid()).Value;
        var longest = new string('q', SearchService.MaximumQueryLength);

        var accepted = SearchService.Plan(app, new SearchQueryRequest(longest) { PageSize = SearchService.MaximumPageSize });
        var smallest = SearchService.Plan(app, new SearchQueryRequest("leave") { PageSize = 1 });
        var tooLong = SearchService.Plan(app, new SearchQueryRequest(longest + "q"));
        var tooLarge = SearchService.Plan(app, new SearchQueryRequest("leave") { PageSize = SearchService.MaximumPageSize + 1 });
        var empty = SearchService.Plan(app, new SearchQueryRequest("leave") { PageSize = 0 });
        var none = SearchService.Plan(app, new SearchQueryRequest(null!) { Page = 0 });
        var narrowApp = Create(Valid(new SearchFeatures(Summary: false, Related: false, MindMap: false))).Value;
        var tooMany = SearchService.Plan(narrowApp, new SearchQueryRequest("leave") { Features = new SearchFeatures(MindMap: true) });

        (accepted.Value.Query.Length, accepted.Value.PageSize).Should().Be((SearchService.MaximumQueryLength, SearchService.MaximumPageSize));
        smallest.Value.PageSize.Should().Be(1);
        Message(tooLong.Error, "query").Should().Be("Say what to look for, in at most 2000 characters.");
        Message(tooLarge.Error, "pageSize").Should().Be("A page holds 1 to 50 results.");
        Fields(empty.Error).Should().Equal("pageSize");
        Fields(none.Error).Should().BeEquivalentTo("query", "page");
        Message(none.Error, "page").Should().Be("The first page is 1.");
        Message(tooMany.Error, "features").Should().Be("Ask only for the features the search app has on.");
        tooMany.Error.Code.Should().Be(SearchAppErrors.Invalid);
    }

    [Fact]
    public void An_answer_with_a_closing_brace_and_no_opening_one__has_no_related_searches_and_no_mind_map()
    {
        FluentActions.Invoking(() => SearchService.Related("queries: } none", "q")).Should().Throw<InvalidOperationException>().WithMessage("The model gave no related searches.");
        FluentActions.Invoking(() => SearchService.MindMap("} {", "q")).Should().Throw<InvalidOperationException>().WithMessage("The model gave no mind map.");
        SearchService.Related("```json\n{\"queries\": [\"carry over\"]}\n```", "q").Should().Equal("carry over");
    }

    private static string Message(Error error, string field) => ((ValidationError)error).Errors[field].Single();

    [Fact]
    public void Results__are_grouped_by_document__in_the_order_of_each_document_s_best_result()
    {
        var annual = ScriptedKnowledge.Chunk("a1", "Annual leave is 25 days.", "Leave.pdf", 0.9);
        var sick = ScriptedKnowledge.Chunk("s1", "Sick leave needs a note.", "Sickness.pdf", 0.8);
        var annualAgain = annual with { Id = "a2", Text = "Leave carries over.", Relevance = 0.7, HighlightedText = "<em>Leave</em> carries over." };

        var groups = SearchService.Group([annual, sick, annualAgain]);

        groups.Select(group => (group.Name, group.Hits, group.BestScore)).Should().Equal(("Leave.pdf", 2, 0.9), ("Sickness.pdf", 1, 0.8));
        groups[0].Results.Select(hit => hit.ChunkId).Should().Equal("a1", "a2");
        groups[0].Results[1].Highlighted.Should().Be("<em>Leave</em> carries over.");
    }

    [Fact]
    public void Related_searches__are_five_at_most__distinct__never_the_query__and_an_answer_without_them_fails()
    {
        var answer = """Sure: {"queries": ["sick leave", "Sick Leave", "annual leave", "", "parental leave", "leave policy", "carry over", "unpaid leave", 7]}""";

        SearchService.Related(answer, "Annual leave").Should().Equal("sick leave", "parental leave", "leave policy", "carry over", "unpaid leave");
        FluentActions.Invoking(() => SearchService.Related("no JSON", "q")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.Related("""{"other": []}""", "q")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.Related("{not json}", "q")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void The_mind_map__has_the_query_as_its_root__three_levels_below_at_most__seven_children_to_a_node()
    {
        var answer = """
            {"label": "ignored", "children": [
              {"label": "Annual leave", "children": [{"label": "Allowance", "children": [{"label": "25 days", "children": [{"label": "too deep"}]}]}]},
              {"label": " "}, {"label": 3}, {"label": "Sick leave"},
              {"label": "a"}, {"label": "b"}, {"label": "c"}, {"label": "d"}, {"label": "e"}, {"label": "f"}]}
            """;

        var map = SearchService.MindMap(answer, "leave");

        map.Label.Should().Be("leave");
        map.Children.Select(child => child.Label).Should().Equal("Annual leave", "Sick leave", "a", "b", "c", "d", "e");
        map.Children[0].Children[0].Children[0].Label.Should().Be("25 days");
        map.Children[0].Children[0].Children[0].Children.Should().BeEmpty("the fourth level is cut");
        FluentActions.Invoking(() => SearchService.MindMap(null, "q")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.MindMap("[1]", "q")).Should().Throw<InvalidOperationException>();
    }
}

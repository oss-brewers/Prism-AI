using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Search;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.6: the search app's parts without a server: its settings and its layer as a version holds it, the checks of a query, the parsing of
/// the model's related searches and mind map, and a search as a person whose grants cover only some of the layer's datasets.</summary>
[Trait("Category", "Unit")]
public sealed class SearchServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StudioApp App(object? settings = null)
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Context, "search", "Search", AppKind.Search,
            Guid.CreateVersion7(), DateTimeOffset.UtcNow).Value!;
        if (settings is not null)
        {
            app.Configure(JsonSerializer.SerializeToElement(settings), DateTimeOffset.UtcNow);
        }

        return app;
    }

    [Fact]
    public void An_apps_settings_have_defaults_and_bounds()
    {
        var plain = SearchSettings.Of(App());
        var set = SearchSettings.Of(App(new { retrieval = "kb-precise", pageSize = 500, summary = false, related = false, mindMap = false, model = "route:fast" }));

        (plain.Retrieval, plain.PageSize, plain.Summary, plain.Related, plain.MindMap, plain.Model).Should().Be(((string?)null, 10, true, true, true, "default:chat"));
        (set.Retrieval, set.PageSize, set.Summary, set.Related, set.MindMap, set.Model).Should().Be(("kb-precise", SearchSettings.MaximumPageSize, false, false, false, "route:fast"));
    }

    [Fact]
    public void A_layer_is_read_from_a_context_layers_version_and_names_its_retrieval_templates()
    {
        var layer = SearchLayer.Read("""
            {"binding":"main","templates":[{"kind":"ingestion","name":"kb-r1","identity":"sha256:aa"},{"kind":"retrieval","name":"kb-s","identity":"sha256:bb"},
             {"kind":"retrieval","name":"kb-precise","identity":"cc"},{"kind":"retrieval"}],"datasets":{"zeta":"ds_z","alpha":"ds_a","odd":3}}
            """)!;

        layer.Binding.Should().Be("main");
        layer.Datasets.Should().Equal("ds_a", "ds_z");
        layer.Retrieval(null).Should().Be("kb-s@sha256:bb");
        layer.Retrieval("kb-precise").Should().Be("kb-precise@sha256:cc");
        layer.Retrieval("missing").Should().BeNull();
        new SearchLayer("main", [], []).Retrieval(null).Should().BeNull();
        SearchLayer.Read("""[{"kind":"workflow","name":"x","version":"1"}]""").Should().BeNull("an agent's or a flow's version is a list");
        SearchLayer.Read("""{"templates":[]}""").Should().BeNull();
        SearchLayer.Read("""{"binding":"main"}""")!.Datasets.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, 1, "q")]
    [InlineData("  ", 1, "q")]
    [InlineData("leave", 0, "page")]
    [InlineData("leave", 1, null)]
    public void A_query_has_a_text_and_a_page_from_one(string? query, int page, string? field)
    {
        var problem = SearchService.Check(query, page);

        if (field is null)
        {
            problem.Should().BeNull();
        }
        else
        {
            problem!.Fields.Single().Field.Should().Be(field);
        }

        SearchService.Check(new string('x', SearchService.MaximumQueryLength + 1), 1).Should().NotBeNull();
    }

    [Fact]
    public void The_models_related_searches_and_mind_map_are_read_from_its_answer_or_refused()
    {
        SearchService.Related("```json\n{\"queries\": [\"a\", \"A\", \"leave\", \"\", 3, \"b\", \"c\", \"d\", \"e\", \"f\"]}\n```", "leave").Should().Equal("a", "b", "c", "d", "e");
        FluentActions.Invoking(() => SearchService.Related("no json", "x")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.Related("{\"other\": 1}", "x")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.Related(null, "x")).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => SearchService.Related("{ broken", "x")).Should().Throw<InvalidOperationException>();

        var deep = new { label = "r", children = new[] { new { label = "1", children = new[] { new { label = "2", children = new[] { new { label = "3", children = new[] { new { label = "4" } } } } } } } } };
        var map = SearchService.MindMap(JsonSerializer.Serialize(deep), "leave");
        map.Label.Should().Be("leave", "the root is the search");
        map.Children[0].Children[0].Children[0].Label.Should().Be("3");
        map.Children[0].Children[0].Children[0].Children.Should().BeEmpty("at most three levels below the root");
        SearchService.MindMap("""{"children":[{"label":" "},{"label":"kept"},{"name":"x"}]}""", "q").Children.Select(c => c.Label).Should().Equal("kept");
        FluentActions.Invoking(() => SearchService.MindMap("[1]", "x")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task A_person_who_may_read_only_some_of_the_layers_datasets_finds_in_those()
    {
        var plane = new FakeContextPlane { EnforcePermissions = false }.Bind(ServerRig.Acme, "main");
        plane.Passages["ds_a"] = [new ContextPassage("a1", "Annual leave is booked online.", "ds_a", "doc_a") { Score = 0.4 }];
        plane.Passages["ds_b"] = [new ContextPassage("b1", "Annual leave is twenty-five days.", "ds_b", "doc_b") { Score = 0.8 }];
        plane.Passages["ds_c"] = [new ContextPassage("c1", "Annual leave secrets.", "ds_c", "doc_c") { Score = 0.9 }];
        plane.RefuseRetrieval = (_, request) => request.Datasets.Count > 1 || request.Datasets.Contains("ds_c")
            ? new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "No such dataset."))
            : null;
        var service = new SearchService(null!, null!, plane);
        var person = new Principal(ServerRig.Acme, "user:bo", PrincipalKind.User);
        var opened = new SearchOpened(App(new { summary = false, related = false, mindMap = false }), new SearchLayer("main", [], ["ds_a", "ds_b", "ds_c"]), null, person,
            new SearchSettings { Summary = false, Related = false, MindMap = false });

        var events = new List<StudioEvent>();
        await foreach (var e in service.SearchAsync(opened, " annual leave ", 1, Ct))
        {
            events.Add(e);
        }

        events.Select(e => e.Type).Should().Equal("results", "done");
        events[0].Data.GetProperty("query").GetString().Should().Be("annual leave");
        events[0].Data.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("document").GetString()).Should().Equal(["doc_b", "doc_a"], "best first, and never a dataset the person may not read");
    }

    [Fact]
    public async Task A_refused_retrieval_is_a_failed_results_section_and_a_layer_without_datasets_finds_nothing()
    {
        var plane = new FakeContextPlane { EnforcePermissions = false }.Bind(ServerRig.Acme, "main");
        plane.RefuseRetrieval = (_, _) => new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, "Down."));
        var service = new SearchService(null!, null!, plane);
        var by = new Principal(ServerRig.Acme, "user:bo", PrincipalKind.User);

        var failed = new List<StudioEvent>();
        await foreach (var e in service.SearchAsync(new SearchOpened(App(), new SearchLayer("main", [], ["ds_a"]), null, by, new SearchSettings()), "leave", 1, Ct))
        {
            failed.Add(e);
        }

        var empty = new List<StudioEvent>();
        await foreach (var e in service.SearchAsync(new SearchOpened(App(), new SearchLayer("main", [], []), null, by, new SearchSettings()), "leave", 1, Ct))
        {
            empty.Add(e);
        }

        failed.Select(e => e.Type).Should().Equal("section.failed", "done");
        failed[0].Data.GetProperty("code").GetString().Should().Be(StudioErrors.ContextUnavailable);
        empty.Select(e => e.Type).Should().Equal("results", "done");
        plane.Retrievals.Should().BeEmpty();
    }
}

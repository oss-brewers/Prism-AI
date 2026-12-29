using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps.Search;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.6, STU-PUB-10: a search app over a context layer and its retrieval template, with no run (L07, section 11). Its results arrive before
/// its summary, which Prism-RAG writes and cites, and its related searches and mind map are model calls of their own; an embed token for a search app
/// searches only its layer, as the app's principal; without a context layer the kind is not offered.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SearchAppTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeContextPlane Plane()
    {
        var plane = ContextLayers.Plane();
        plane.EnforcePermissions = false;
        plane.Passages["ds_handbook"] =
        [
            new ContextPassage("c1", "Annual leave is twenty-five days a year.", "ds_handbook", "doc_handbook") { DocumentName = "Handbook.pdf", Pages = [3], Score = 0.9, Ref = "ref-c1" },
            new ContextPassage("c2", "Annual leave is booked through the portal.", "ds_handbook", "doc_portal") { DocumentName = "Portal.pdf", Pages = [1], Score = 0.7, Ref = "ref-c2" },
        ];
        plane.Passages["ds_policies"] = [new ContextPassage("p1", "Annual reviews take place in May.", "ds_policies", "doc_reviews") { DocumentName = "Reviews.pdf" }];
        return plane;
    }

    private static FakeModelPlane Models() => new()
    {
        EnforcePermissions = false,
        ChatClients = _ => new Scripted(system => system.Contains("Suggest five searches", StringComparison.Ordinal)
            ? """{"queries": ["How is annual leave booked?", "annual leave", "Can leave be carried over?"]}"""
            : """{"label": "x", "children": [{"label": "Allowance", "children": [{"label": "Twenty-five days"}]}, {"label": "Booking"}]}"""),
    };

    // A rig with a published context layer kb over the dataset handbook, and a search app of it, live at version 1.
    private static async Task<(ServerRig Rig, FakeContextPlane Plane, FakeModelPlane Models, Browser Builder)> CreateAsync(PostgreSqlFixture postgres, string access = "members",
        object? settings = null, Prism.Studio.Apps.Streams.StreamLimits? limits = null)
    {
        var plane = Plane();
        var models = Models();
        var rig = await ServerRig.CreateAsync(postgres, limits, configure: s =>
        {
            s.AddSingleton<IContextPlane>(plane);
            s.AddSingleton<IModelPlane>(models);
        });
        var (builder, _, design) = await PublishRoutesTests.DesignAsync(rig, design: "kb", kind: "context");
        await ContextLayers.PublishAsync(builder, design, ContextLayers.Layer());
        await AppAsync(rig, builder, "handbook-search", "kb", access, settings);
        return (rig, plane, models, builder);
    }

    private static async Task AppAsync(ServerRig rig, Browser builder, string slug, string design, string access, object? settings = null)
    {
        var (made, body) = await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/apps", new { name = slug, slug, kind = "search", design = $"support/{design}", access });
        made.StatusCode.Should().Be(HttpStatusCode.Created, body.ToString());
        await ContextLayers.TextAsync(rig, $"UPDATE prism_studio.apps SET live_version = 1, settings = '{JsonSerializer.Serialize(settings ?? new { })}' WHERE slug = '{slug}'");
    }

    private static async Task<(HttpStatusCode Status, List<(string Type, JsonElement Data)> Events, string Body)> SearchAsync(ServerRig rig, string path)
    {
        using var request = rig.Request(HttpMethod.Get, path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await rig.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.OK ? PublicRig.Events(body) : [], body);
    }

    [Fact]
    public async Task The_results_arrive_before_the_summary_and_each_section_follows_as_its_own_part()
    {
        var (rig, plane, models, _) = await CreateAsync(postgres);
        await using var owned = rig;

        var (status, events, body) = await SearchAsync(rig, "apps/handbook-search/search?q=annual%20leave");

        status.Should().Be(HttpStatusCode.OK, body);
        var types = events.Select(e => e.Type).ToList();
        types[0].Should().Be("results");
        types.Should().ContainInConsecutiveOrder("summary.completed", "related", "mindmap", "done");
        types.IndexOf("summary.delta").Should().BeGreaterThan(0, "the summary is streamed after the results");
        var results = events[0].Data;
        results.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("documentName").GetString()).Should().Equal("Handbook.pdf", "Portal.pdf");
        results.GetProperty("documents")[0].GetProperty("passages")[0].GetProperty("text").GetString().Should().Be("Annual leave is twenty-five days a year.");
        var summary = events.Single(e => e.Type == "summary.completed").Data;
        summary.GetProperty("citations").GetArrayLength().Should().Be(2);
        summary.GetProperty("sources")[0].GetProperty("documentName").GetString().Should().Be("Handbook.pdf");
        events.Single(e => e.Type == "related").Data.GetProperty("queries").EnumerateArray().Select(q => q.GetString())
            .Should().Equal(["How is annual leave booked?", "Can leave be carried over?"], "the query itself is not a related search");
        var map = events.Single(e => e.Type == "mindmap").Data.GetProperty("mindMap");
        (map.GetProperty("label").GetString(), map.GetProperty("children")[0].GetProperty("children")[0].GetProperty("label").GetString()).Should().Be(("annual leave", "Twenty-five days"));

        // Retrieval and the summary as the member, with the layer's pinned retrieval template; the model calls as the app, by their features.
        var (by, request) = plane.Retrievals.First();
        (by.Kind, request.Template!.StartsWith("kb-s@sha256:", StringComparison.Ordinal), request.TopN, request.Offset).Should().Be((PrincipalKind.User, true, 10, 0));
        request.Datasets.Should().Equal("ds_handbook");
        plane.Answers.Single().Request.Template.Should().Be(request.Template);
        models.ChatRequests.Select(c => c.Feature).Should().Equal(SearchService.RelatedFeature, SearchService.MindMapFeature);
        models.ChatRequests.Should().OnlyContain(c => c.By.Kind == PrincipalKind.App);
        (await ContextLayers.CountAsync(rig, "SELECT count(*) FROM prism_studio.run_links")).Should().Be(0, "a search has no run");
    }

    [Fact]
    public async Task A_later_page_has_its_results_alone_and_a_section_that_fails_leaves_the_others()
    {
        var (rig, plane, models, _) = await CreateAsync(postgres, settings: new { pageSize = 1, summary = false });
        await using var owned = rig;
        models.ChatClients = target => throw new InvalidOperationException("The model is down.");

        var (_, second, _) = await SearchAsync(rig, "apps/handbook-search/search?q=annual%20leave&page=2");
        var (_, first, _) = await SearchAsync(rig, "apps/handbook-search/search?q=annual%20leave");

        second.Select(e => e.Type).Should().Equal("results", "done");
        second[0].Data.GetProperty("documents").EnumerateArray().Select(d => d.GetProperty("documentName").GetString()).Should().Equal("Portal.pdf");
        plane.Retrievals.First().Request.Offset.Should().Be(1);
        first.Select(e => e.Type).Should().Equal("results", "section.failed", "section.failed", "done");
        first.Where(e => e.Type == "section.failed").Select(e => e.Data.GetProperty("section").GetString()).Should().Equal("related", "mindmap");
        plane.Answers.Should().BeEmpty("the app has no summary");
    }

    [Fact]
    public async Task An_embed_token_for_a_search_app_searches_only_its_layer_as_the_app()
    {
        var (rig, plane, _, builder) = await CreateAsync(postgres, access: "link");
        await using var owned = rig;
        (await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/solutions/support/designs", new { slug = "policies", name = "Policies", kind = "context" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        await ContextLayers.PublishAsync(builder, $"{ContextLayers.Acme}/solutions/support/designs/policies",
            JsonNode.Parse(ContextLayers.Layer().ToJsonString().Replace("\"handbook\"", "\"policies\"", StringComparison.Ordinal))!);
        await AppAsync(rig, builder, "policy-search", "policies", "link");
        var app = Guid.Parse((await ContextLayers.TextAsync(rig, "SELECT id FROM prism_studio.apps WHERE slug = 'handbook-search'"))!);
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, app));

        var (described, page) = await visitor.SendAsync(HttpMethod.Get, string.Empty);
        var response = await visitor.SendAsync(visitor.Request(HttpMethod.Get, "/search?q=annual%20leave%20reviews", accept: "text/event-stream"));
        var events = PublicRig.Events(await response.Content.ReadAsStringAsync(Ct));

        described.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        (page.GetProperty("name").GetString(), page.GetProperty("kind").GetString()).Should().Be(("handbook-search", "search"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        events[0].Type.Should().Be("results");
        events[0].Data.GetProperty("documents").EnumerateArray().Should().OnlyContain(d => d.GetProperty("dataset").GetString() == "ds_handbook");
        plane.Retrievals.Should().OnlyContain(r => r.By.Subject == $"app:{app}" && r.Request.Datasets.SequenceEqual(new[] { "ds_handbook" }));
        plane.Answers.Should().OnlyContain(a => a.Request.Datasets.SequenceEqual(new[] { "ds_handbook" }), "the summary too reads only the app's layer");
    }

    [Fact]
    public async Task A_query_is_checked_and_a_chat_app_or_an_app_not_live_is_no_search_page()
    {
        var (rig, _, _, builder) = await CreateAsync(postgres);
        await using var owned = rig;
        await AppAsync(rig, builder, "draft-search", "kb", "members");
        await ContextLayers.TextAsync(rig, "UPDATE prism_studio.apps SET live_version = NULL WHERE slug = 'draft-search'");

        var (empty, _, emptyBody) = await SearchAsync(rig, "apps/handbook-search/search?q=%20");
        var (chat, _, _) = await SearchAsync(rig, "apps/plain/search?q=leave");
        var (draft, _, draftBody) = await SearchAsync(rig, "apps/draft-search/search?q=leave");

        empty.Should().Be(HttpStatusCode.BadRequest, emptyBody);
        chat.Should().Be(HttpStatusCode.NotFound);
        draft.Should().Be(HttpStatusCode.Conflict, draftBody);
        draftBody.Should().Contain(StudioErrors.AppNotLive);
    }

    [Fact]
    public async Task A_visitors_query_is_checked_and_a_search_counts_against_the_streams_a_caller_may_hold()
    {
        var (rig, plane, _, _) = await CreateAsync(postgres, access: "link", limits: new Prism.Studio.Apps.Streams.StreamLimits(perUser: 0));
        await using var owned = rig;
        var app = Guid.Parse((await ContextLayers.TextAsync(rig, "SELECT id FROM prism_studio.apps WHERE slug = 'handbook-search'"))!);
        var visitor = new Visitor(rig, await PublicRig.TokenAsync(rig, app));

        var blank = await visitor.SendAsync(visitor.Request(HttpMethod.Get, "/search?q=", accept: "text/event-stream"));
        var limited = await visitor.SendAsync(visitor.Request(HttpMethod.Get, "/search?q=leave", accept: "text/event-stream"));
        var (member, _, _) = await SearchAsync(rig, "apps/handbook-search/search?q=leave");

        blank.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        member.Should().Be(HttpStatusCode.Forbidden, "an app open by link is not every member's");
        plane.Retrievals.Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_context_layer_the_kind_search_is_not_offered()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (builder, _, _) = await PublishRoutesTests.DesignAsync(rig, design: "kb", kind: "context");

        var (made, body) = await builder.SendAsync(HttpMethod.Post, $"{ContextLayers.Acme}/apps", new { name = "Search", kind = "search", design = "support/kb" });
        var (status, _, searched) = await SearchAsync(rig, "apps/handbook-search/search?q=leave");

        made.StatusCode.Should().Be(HttpStatusCode.Conflict, body.ToString());
        body.GetProperty("code").GetString().Should().Be(StudioErrors.ContextNotInstalled);
        status.Should().Be(HttpStatusCode.Conflict);
        searched.Should().Contain(StudioErrors.ContextNotInstalled);
    }

    // A model that answers by the system message it is given.
    private sealed class Scripted(Func<string, string> answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer(messages.FirstOrDefault(m => m.Role == ChatRole.System)?.Text ?? string.Empty))));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

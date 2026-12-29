using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Client;
using PrismRag.Conversations.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>What the search app's tests take from the received publishing tests, which T9.2 deleted with the code they tested: the text a
/// scripted model was shown.</summary>
internal static class Publishing
{
    public static string Seen(ScriptedChatRequest request) =>
        string.Join("\n", request.Messages.Select(message => message.Text)) + "\n" + request.Options?.Instructions;
}

/// <summary>The completions host with the search's features scripted.</summary>
public sealed class SearchHost : CompletionsHost
{
    public SearchHost(PostgresFixture server)
        : base(server)
    {
        Script.Features.Add("search.summary");
        Script.Features.Add("search.related");
        Script.Features.Add("search.mindmap");
    }

    public static readonly RankedChunk Annual = ScriptedKnowledge.Chunk("a1", "Annual leave is 25 days a year.", "Leave policy.pdf", 0.9) with { HighlightedText = "<em>Annual</em> <em>leave</em> is 25 days a year.", HeadingPath = ["Leave", "Annual"] };

    public static readonly RankedChunk Sick = ScriptedKnowledge.Chunk("s1", "Sick leave needs a doctor's note after three days.", "Sickness.pdf", 0.8);

    public static readonly RankedChunk Carry = Annual with { Id = "a2", Text = "Five days of annual leave carry over.", HighlightedText = null, Relevance = 0.7 };

    /// <summary>A search app of the client's, with the settings given over a dataset of its own.</summary>
    public static async Task<string> AppAsync(PrismRagClient client, object? features = null, string sharing = "private")
    {
        var dataset = await DatasetAsync(client);
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/search-apps", new { name = $"Search {IdFactory.System.NewGuid():N}", datasets = new[] { dataset }, chatModel = ChatModel, features = features ?? new { summary = true, related = true, mindMap = true }, sharingScope = sharing });
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    /// <summary>Searches and reads the whole event stream.</summary>
    public static async Task<(HttpStatusCode Status, string? ContentType, IReadOnlyList<CompletionStreamEvent> Events, string Body)> SearchAsync(PrismRagClient client, string path, object request)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(request) };
        using var response = await client.Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? CompletionStreamEvent.Parse(body) : [], body);
    }
}

/// <summary>A search's sections (design document 06, section 16; FR-SRCH-001…003), over scripted retrieval and a scripted model.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class SearchServiceTests : IClassFixture<SearchHost>, IDisposable
{
    private readonly SearchHost _fixture;

    public SearchServiceTests(SearchHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
        fixture.Knowledge.Chunks = [SearchHost.Annual, SearchHost.Sick, SearchHost.Carry];
    }

    public void Dispose() => _fixture.Reset();

    private static IReadOnlyList<string> Names(IReadOnlyList<CompletionStreamEvent> events) => [.. events.Select(found => found.Name)];

    [Fact]
    public async Task Results__come_first__grouped_by_document__then_the_summary_streamed_and_cited__the_related_searches_and_the_mind_map()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner);
        var summary = _fixture.Script.AnswerStreaming("Annual leave is 25 days [ID:1]. ", "Sick leave needs a note [ID:2]. ", "Pets are welcome [ID:9].");
        var related = _fixture.Answer("""{"queries": ["sick leave", "carry over", "parental leave", "leave policy", "unpaid leave", "holidays"]}""");
        var mindMap = _fixture.Answer("""{"label": "x", "children": [{"label": "Annual leave", "children": [{"label": "25 days"}]}, {"label": "Sick leave"}]}""");

        var (status, type, events, body) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "How much leave?" });

        status.Should().Be(HttpStatusCode.OK, body);
        type.Should().Be("text/event-stream");
        Names(events).Should().StartWith(["results", "summary.delta"]).And.EndWith(["summary.completed", "related", "mindmap", "done"]);
        events.Select(found => found.Id).Should().OnlyHaveUniqueItems();

        var results = events[0].Data;
        var documents = results.GetProperty("documents").EnumerateArray().ToList();
        documents.Select(document => (document.GetProperty("name").GetString(), document.GetProperty("hits").GetInt32())).Should().Equal(("Leave policy.pdf", 2), ("Sickness.pdf", 1));
        documents[0].GetProperty("results")[0].GetProperty("highlighted").GetString().Should().Be("<em>Annual</em> <em>leave</em> is 25 days a year.");
        results.GetProperty("allDocuments").GetArrayLength().Should().Be(2);
        results.GetProperty("total").GetInt32().Should().Be(3);

        string.Concat(events.Where(found => found.Name == "summary.delta").Select(found => found.Data.GetProperty("text").GetString())).Should().StartWith("Annual leave is 25 days");
        var completed = events.Single(found => found.Name == "summary.completed").Data;
        completed.GetProperty("sources").EnumerateArray().Select(source => source.GetProperty("chunkId").GetString()).Should().BeEquivalentTo("a1", "s1");
        completed.GetProperty("citations").EnumerateArray().SelectMany(span => span.GetProperty("sources").EnumerateArray().Select(source => source.GetInt32())).Should().NotContain(9, "a marker that names no source given is dropped");
        Publishing.Seen(summary.Requests.Single()).Should().Contain("Annual leave is 25 days a year.").And.Contain("How much leave?");

        events.Single(found => found.Name == "related").Data.GetProperty("queries").EnumerateArray().Select(query => query.GetString()).Should().HaveCount(5);
        Publishing.Seen(related.Requests.Single()).Should().Contain("How much leave?");
        var map = events.Single(found => found.Name == "mindmap").Data.GetProperty("mindMap");
        map.GetProperty("label").GetString().Should().Be("How much leave?");
        map.GetProperty("children").EnumerateArray().Select(child => child.GetProperty("label").GetString()).Should().Equal("Annual leave", "Sick leave");
        Publishing.Seen(mindMap.Requests.Single()).Should().Contain("Leave policy.pdf: Leave > Annual");
    }

    [Fact]
    public async Task Each_feature__is_toggled_on_its_own__and_none_asks_the_model_nothing()
    {
        using var owner = await _fixture.OwnerAsync();
        var onlyRelated = await SearchHost.AppAsync(owner, new { related = true });
        var none = await SearchHost.AppAsync(owner, new { });
        var all = await SearchHost.AppAsync(owner);
        _fixture.Answer("""{"queries": ["a", "b"]}""");

        var (_, _, relatedOnly, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{onlyRelated}/search", new { query = "leave" });
        var (_, _, plain, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{none}/search", new { query = "leave" });
        var (_, _, narrowed, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{all}/search", new { query = "leave", features = new { mindMap = false, summary = false, related = false } });
        var (refused, _, _, refusal) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{none}/search", new { query = "leave", features = new { summary = true } });

        Names(relatedOnly).Should().Equal("results", "related", "done");
        Names(plain).Should().Equal("results", "done");
        Names(narrowed).Should().Equal("results", "done");
        refused.Should().Be(HttpStatusCode.BadRequest, refusal);
        _fixture.ChatRequests.Should().Be(1);
    }

    [Fact]
    public async Task A_section_that_fails__is_reported__and_the_next_goes_on__a_failed_retrieval_ends_the_search__nothing_found_generates_nothing()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, new { summary = true, related = true });
        _fixture.Chats.Enqueue(new ScriptedChatClient().Throw(new InvalidOperationException("down")));
        _fixture.Answer("""{"queries": ["sick leave"]}""");

        var (_, _, failed, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave" });
        _fixture.Knowledge.Chunks = [];
        var (_, _, empty, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave" });
        _fixture.Knowledge.Failure = PrismRag.SharedKernel.Error.Unprocessable("retrieval.models_mismatch", "The datasets use different embedding models.");
        var (_, _, refused, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave" });

        Names(failed).Should().Equal("results", "section.failed", "related", "done");
        failed[1].Data.GetProperty("section").GetString().Should().Be("summary");
        Names(empty).Should().Equal("results", "done");
        Names(refused).Should().Equal("section.failed", "done");
        refused[0].Data.GetProperty("code").GetString().Should().Be("retrieval.models_mismatch");
    }

    [Fact]
    public async Task Each_section_that_fails__is_named_with_its_code_and_why__and_a_failed_retrieval_says_what_failed()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner);
        for (var section = 0; section < 3; section++)
        {
            _fixture.Chats.Enqueue(new ScriptedChatClient().Throw(new InvalidOperationException("down")));
        }

        var (_, _, failed, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave" });
        _fixture.Knowledge.Failure = PrismRag.SharedKernel.Error.Unprocessable("retrieval.models_mismatch", "The datasets use different embedding models.");
        var (_, _, refused, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave" });

        Names(failed).Should().Equal("results", "section.failed", "section.failed", "section.failed", "done");
        failed.Skip(1).Take(3).Select(found => (found.Data.GetProperty("section").GetString(), found.Data.GetProperty("code").GetString(), found.Data.GetProperty("detail").GetString())).Should().Equal(
            ("summary", "search.section_failed", "The summary could not be written."),
            ("related", "search.section_failed", "The related could not be written."),
            ("mindmap", "search.section_failed", "The mindmap could not be written."));
        (refused[0].Data.GetProperty("section").GetString(), refused[0].Data.GetProperty("detail").GetString()).Should().Be(("results", "The datasets use different embedding models."));
    }

    [Fact]
    public async Task The_model__writes_at_the_app_s_temperature__the_related_searches_and_mind_map_as_JSON__from_each_result_s_document_and_headings()
    {
        using var owner = await _fixture.OwnerAsync();
        var dataset = await ConversationsHost.DatasetAsync(owner);
        var (created, body, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/search-apps", new { name = "Warm search", datasets = new[] { dataset }, chatModel = ConversationsHost.ChatModel, features = new { summary = true, related = true, mindMap = true }, temperature = 0.3 });
        created.Should().Be(HttpStatusCode.Created, body.ToString());
        var summary = _fixture.Script.AnswerStreaming("Annual leave is 25 days [ID:1].");
        var related = _fixture.Answer("""{"queries": ["sick leave"]}""");
        var mindMap = _fixture.Answer("""{"label": "x", "children": [{"label": "Annual leave"}]}""");

        var (status, _, events, text) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{body.GetProperty("id").GetString()}/search", new { query = "How much leave?" });

        status.Should().Be(HttpStatusCode.OK, text);
        Names(events).Should().EndWith(["summary.completed", "related", "mindmap", "done"]);
        summary.Requests.Single().Options!.Temperature.Should().Be(0.3f);
        foreach (var client in new[] { related, mindMap })
        {
            var options = client.Requests.Single().Options!;
            options.Temperature.Should().Be(0.3f);
            options.ResponseFormat.Should().BeOfType<ChatResponseFormatJson>();
        }

        var seen = Publishing.Seen(mindMap.Requests.Single());
        seen.Should().Contain("- Leave policy.pdf: Leave > Annual").And.Contain("- Sickness.pdf").And.NotContain("Sickness.pdf:", "a result without headings is named by its document alone");
    }

    [Fact]
    public async Task A_page__asks_retrieval_for_its_offset_and_size__with_highlighting__and_a_later_page_generates_nothing()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner);

        var (_, _, events, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave", page = 3, pageSize = 4 });

        var request = _fixture.Knowledge.Requests.Single();
        (request.Offset, request.Settings.TopN, request.Settings.Highlight).Should().Be((8, 4, true));
        Names(events).Should().Equal("results", "done");
        events[0].Data.GetProperty("page").GetInt32().Should().Be(3);
    }
}

/// <summary>The search apps' routes (FR-SRCH-001, FR-SRCH-003, FR-SRCH-004): the app, its search, its document filter, and the public search an embed token opens.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class SearchEndpointsTests : IClassFixture<SearchHost>, IDisposable
{
    private const string Origin = "https://intranet.example.com";

    private readonly SearchHost _fixture;

    public SearchEndpointsTests(SearchHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
        fixture.Knowledge.Chunks = [SearchHost.Annual, SearchHost.Sick];
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task An_app__is_created__read__listed__changed_and_deleted__and_its_settings_are_checked()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, sharing: "workspace");

        var (read, body, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/search-apps/{app}");
        var (_, list, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/search-apps");
        var (changed, after, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/search-apps/{app}", new { name = "Handbook", datasets = body.GetProperty("datasets"), features = new { summary = false }, temperature = 0.5 });
        var (refused, problem, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/search-apps", new { name = "No model", datasets = body.GetProperty("datasets"), features = new { summary = true } });
        var (deleted, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/search-apps/{app}");
        var (gone, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/search-apps/{app}");

        read.Should().Be(HttpStatusCode.OK);
        body.GetProperty("features").GetProperty("mindMap").GetBoolean().Should().BeTrue();
        list.EnumerateArray().Select(found => found.GetProperty("id").GetString()).Should().Contain(app);
        changed.Should().Be(HttpStatusCode.OK, after.ToString());
        (after.GetProperty("name").GetString(), after.GetProperty("temperature").GetDouble(), after.GetProperty("sharingScope").GetString()).Should().Be(("Handbook", 0.5, "workspace"));
        refused.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("code").GetString().Should().Be(SearchAppErrors.Invalid);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_search__streams_typed_sections__filters_by_document__and_a_bad_request_is_refused_before_streaming()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, new { });
        var document = SearchHost.Sick.Document.ToString();

        var (status, type, events, body) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = "leave", documents = new[] { document } });
        var (refused, refusedType, _, problem) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{app}/search", new { query = " " });
        var (missing, _, _, _) = await SearchHost.SearchAsync(owner, $"api/v1/search-apps/{Guid.Empty}/search", new { query = "leave" });

        status.Should().Be(HttpStatusCode.OK, body);
        type.Should().Be("text/event-stream");
        events.Select(found => found.Name).Should().Equal("results", "done");
        _fixture.Knowledge.Requests.Single().Documents.Should().Equal(SearchHost.Sick.Document);
        refused.Should().Be(HttpStatusCode.BadRequest);
        refusedType.Should().Be("application/problem+json");
        JsonElement.Parse(problem).GetProperty("code").GetString().Should().Be(SearchAppErrors.Invalid);
        missing.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_embed_token__opens_its_public_app_only__from_its_origins__and_searches_it__a_closed_app_is_not_found()
    {
        using var owner = await _fixture.OwnerAsync();
        var app = await SearchHost.AppAsync(owner, new { });
        var other = await SearchHost.AppAsync(owner, new { });
        var (early, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/search-apps/{app}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = TimeProvider.System.GetUtcNow().AddDays(7) });
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/search-apps/{app}/publishing", new { @public = true })).Status.Should().Be(HttpStatusCode.OK);
        (await ConversationsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/search-apps/{other}/publishing", new { @public = true })).Status.Should().Be(HttpStatusCode.OK);
        var (issued, token, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/search-apps/{app}/embed-tokens", new { allowedOrigins = new[] { Origin }, expiresAt = TimeProvider.System.GetUtcNow().AddDays(7) });
        using var visitor = Visitor(token.GetProperty("token").GetString()!, Origin);
        using var elsewhere = Visitor(token.GetProperty("token").GetString()!, "https://evil.example.com");

        var (described, description, _) = await ConversationsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/public/search-apps/{app}");
        var (searched, _, events, body) = await SearchHost.SearchAsync(visitor, $"api/v1/public/search-apps/{app}/search", new { query = "leave" });
        var (otherApp, _, _) = await ConversationsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/public/search-apps/{other}");
        var (managed, _, _) = await ConversationsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/search-apps/{app}");
        var (wrongOrigin, _, _) = await ConversationsHost.SendAsync(elsewhere, HttpMethod.Get, $"api/v1/public/search-apps/{app}");
        var (publishing, settings, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/search-apps/{app}/publishing");
        var (revoked, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/search-apps/{app}/embed-tokens/{token.GetProperty("id").GetString()}");
        var (afterRevoke, _, _) = await ConversationsHost.SendAsync(visitor, HttpMethod.Get, $"api/v1/public/search-apps/{app}");

        early.Should().Be(HttpStatusCode.Conflict, "an app not open to the public has no embed tokens");
        issued.Should().Be(HttpStatusCode.Created, token.ToString());
        described.Should().Be(HttpStatusCode.OK, description.ToString());
        description.GetProperty("id").GetString().Should().Be(app);
        searched.Should().Be(HttpStatusCode.OK, body);
        events.Select(found => found.Name).Should().Equal("results", "done");
        otherApp.Should().Be(HttpStatusCode.NotFound, "a token opens the one app it names");
        managed.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        wrongOrigin.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
        (publishing, settings.GetProperty("public").GetBoolean()).Should().Be((HttpStatusCode.OK, true));
        revoked.Should().Be(HttpStatusCode.NoContent);
        afterRevoke.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_viewer_searches_a_shared_app__but_changes_nothing__and_does_not_see_a_private_one()
    {
        using var owner = await _fixture.OwnerAsync();
        using var viewer = await _fixture.MemberAsync("viewer");
        var shared = await SearchHost.AppAsync(owner, new { }, sharing: "workspace");
        var hidden = await SearchHost.AppAsync(owner, new { });

        var (searched, _, events, _) = await SearchHost.SearchAsync(viewer, $"api/v1/search-apps/{shared}/search", new { query = "leave" });
        var (changed, _, _) = await ConversationsHost.SendAsync(viewer, HttpMethod.Put, $"api/v1/search-apps/{shared}", new { name = "Mine" });
        var (published, _, _) = await ConversationsHost.SendAsync(viewer, HttpMethod.Put, $"api/v1/search-apps/{shared}/publishing", new { @public = true });
        var (secret, _, _) = await ConversationsHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/search-apps/{hidden}");
        var (_, list, _) = await ConversationsHost.SendAsync(viewer, HttpMethod.Get, "api/v1/search-apps");

        searched.Should().Be(HttpStatusCode.OK);
        events.Should().NotBeEmpty();
        changed.Should().Be(HttpStatusCode.Forbidden);
        published.Should().Be(HttpStatusCode.Forbidden);
        secret.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        list.EnumerateArray().Select(found => found.GetProperty("id").GetString()).Should().Contain(shared).And.NotContain(hidden);
    }

    private PrismRagClient Visitor(string token, string origin)
    {
        var client = _fixture.Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        client.Http.DefaultRequestHeaders.TryAddWithoutValidation("Origin", origin);
        return client;
    }
}

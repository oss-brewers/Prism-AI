using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>A web search provider that answers what it is given, and records what it was asked.</summary>
public sealed class FakeWebSearch : IWebSearchProvider
{
    public const string Id = "fakeweb";

    public WebSearchDescriptor Descriptor { get; } = new() { Id = Id, DisplayName = "Fake web", RequiresCredential = true };

    public System.Collections.ObjectModel.Collection<WebSearchRequest> Requests { get; } = [];

    public IReadOnlyList<WebResult> Results { get; set; } = [new("Leave news", new Uri("https://news.example.com/leave"), "Leave rises to 30 days next year.")];

    public Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(Results);
    }
}

/// <summary>A text-to-speech model that yields its first chunk at once and the rest when released.</summary>
public sealed class GatedSpeech : ITextToSpeech
{
    public TaskCompletionSource Release { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Reset() => Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async IAsyncEnumerable<AudioChunk> SynthesizeAsync(string text, SpeechOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new AudioChunk(new byte[] { 1, 2, 3 }, "audio/mpeg");
        await Release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        yield return new AudioChunk(new byte[] { 4, 5 }, "audio/mpeg");
    }
}

/// <summary>The completions host with web search, follow-up suggestions and speech scripted.</summary>
public sealed class ChatFeaturesHost : CompletionsHost
{
    public ChatFeaturesHost(PostgresFixture server)
        : base(server)
    {
        Script.Features.Add("chat.related");
        Script.WebSearch.Add(Web);
        Script.TextToSpeech = Speech;
    }

    public FakeWebSearch Web { get; } = new();

    public GatedSpeech Speech { get; } = new();
}

/// <summary>Web search in chat (FR-CHAT-012, FR-RET-041): offered only with a provider, its results cited apart from the corpus.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class WebSearchChatTests : IClassFixture<ChatFeaturesHost>, IDisposable
{
    private readonly ChatFeaturesHost _fixture;

    public WebSearchChatTests(ChatFeaturesHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
        fixture.Web.Requests.Clear();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task Without_a_provider__the_toggle_is_hidden__and_a_message_that_turns_it_on_is_refused()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Plain" });

        var (_, read, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/assistants/{assistant}");
        var (status, _, _, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "Any news?", webSearch = true });
        var (_, providers, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Get, "api/v1/web-search-providers");

        read.TryGetProperty("webSearch", out var webSearch).Should().BeTrue();
        webSearch.ValueKind.Should().Be(JsonValueKind.Null, "a client hides the toggle");
        status.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("webSearch");
        providers.EnumerateArray().Should().ContainSingle(provider => provider.GetProperty("id").GetString() == FakeWebSearch.Id && provider.GetProperty("requiresApiKey").GetBoolean());
    }

    [Fact]
    public async Task A_provider__must_be_enabled__and_one_that_needs_a_key_is_given_one__which_is_never_shown()
    {
        using var owner = await _fixture.OwnerAsync();

        var (unknown, unknownBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Web", webSearch = new { provider = "nowhere" } });
        var (keyless, keylessBody, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Web", webSearch = new { provider = FakeWebSearch.Id } });
        var (created, assistant, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Web", webSearch = new { provider = FakeWebSearch.Id, maxResults = 3, apiKey = "web-key-1" } });
        var (tooMany, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants", new { name = "Web", webSearch = new { provider = FakeWebSearch.Id, maxResults = 11, apiKey = "k" } });

        unknown.Should().Be(HttpStatusCode.BadRequest);
        unknownBody.ToString().Should().Contain("webSearch.provider").And.Contain(FakeWebSearch.Id);
        keyless.Should().Be(HttpStatusCode.BadRequest);
        keylessBody.ToString().Should().Contain("webSearch.apiKey");
        created.Should().Be(HttpStatusCode.Created, assistant.ToString());
        var webSearch = assistant.GetProperty("webSearch");
        (webSearch.GetProperty("provider").GetString(), webSearch.GetProperty("maxResults").GetInt32(), webSearch.GetProperty("hasApiKey").GetBoolean()).Should().Be((FakeWebSearch.Id, 3, true));
        assistant.ToString().Should().NotContain("web-key-1");
        tooMany.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Web_results__are_sources_of_kind_web__numbered_after_the_corpus__and_cited_apart()
    {
        using var owner = await _fixture.OwnerAsync();
        var (_, created, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/assistants",
            new { name = "Web", datasets = new[] { DatasetId.New().ToString() }, webSearch = new { provider = FakeWebSearch.Id, maxResults = 2, apiKey = "web-key-1" } });
        var assistant = created.GetProperty("id").GetString()!;
        _fixture.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Every employee has 25 days of annual leave.")];
        var answer = _fixture.Answer("You have 25 days [ID:1]. It rises to 30 next year [ID:2].");

        var (status, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How much leave?", webSearch = true });
        _fixture.Answer("25 days [ID:1].");
        var (plainStatus, _, _, _) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How much leave, without the web?" });

        status.Should().Be(HttpStatusCode.OK, body);
        var request = _fixture.Web.Requests[0];
        (request.Query, request.MaximumResults, request.ApiKey).Should().Be(("How much leave?", 2, "web-key-1"));
        answer.Requests[0].Options!.Instructions.Should().Contain("<source id=\"2\"").And.Contain("Leave rises to 30 days next year.");
        var references = events.Single(item => item.Name == CompletionEvents.Citations).Data.GetProperty("references").EnumerateArray().ToList();
        references.Select(reference => (reference.GetProperty("id").GetInt32(), reference.GetProperty("kind").GetString())).Should().Equal((1, "corpus"), (2, "web"));
        references[1].GetProperty("sourceUrl").GetString().Should().Be("https://news.example.com/leave");
        (references[1].TryGetProperty("document", out var document) ? document.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
        plainStatus.Should().Be(HttpStatusCode.OK);
        _fixture.Web.Requests.Should().ContainSingle("a message that leaves the toggle off searches only the datasets");
    }
}

/// <summary>Follow-up questions after an answer (FR-CHAT-017).</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class RelatedQuestionsTests : IClassFixture<ChatFeaturesHost>, IDisposable
{
    private readonly ChatFeaturesHost _fixture;

    public RelatedQuestionsTests(ChatFeaturesHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    private static async Task<string> AssistantAsync(Client.PrismRagClient owner, bool related = true) =>
        await CompletionsHost.AssistantAsync(owner, new { name = "Helper", features = new { relatedQuestions = related } });

    [Fact]
    public async Task Three_suggestions__follow_the_citations__before_the_usage()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await AssistantAsync(owner);
        _fixture.Answer("Leave is 25 days.");
        var suggestions = _fixture.Answer("""{"questions": ["Can leave carry over?", "How do I book leave?", "Is sick leave separate?", "A fourth?"]}""");

        var (_, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How much leave?" });

        var names = events.Select(item => item.Name).Distinct().ToList();
        names.Should().ContainInOrder(CompletionEvents.Citations, CompletionEvents.RelatedQuestions, CompletionEvents.Usage, CompletionEvents.Completed);
        events.Single(item => item.Name == CompletionEvents.RelatedQuestions).Data.GetProperty("questions").EnumerateArray().Select(item => item.GetString())
            .Should().Equal("Can leave carry over?", "How do I book leave?", "Is sick leave separate?");
        suggestions.Requests[0].Messages[0].Text.Should().Contain("How much leave?").And.Contain("Leave is 25 days.");
        body.Should().NotContain("A fourth?");
    }

    [Fact]
    public async Task A_failed_suggestion__hides_the_section__and_an_assistant_without_the_feature_asks_nothing()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await AssistantAsync(owner);
        var plain = await AssistantAsync(owner, related: false);
        _fixture.Answer("Leave is 25 days.");
        _fixture.Chats.Enqueue(new ScriptedChatClient().Throw(new HttpRequestException("down")));
        _fixture.Answer("Travel is booked at the desk.");

        var (status, _, failed, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "How much leave?" });
        var (_, _, without, _) = await CompletionsHost.StreamAsync(owner, plain, new { question = "How is travel booked?" });

        status.Should().Be(HttpStatusCode.OK, body);
        failed.Select(item => item.Name).Should().NotContain(CompletionEvents.RelatedQuestions).And.Contain(CompletionEvents.Completed);
        without.Select(item => item.Name).Should().NotContain(CompletionEvents.RelatedQuestions);
        _fixture.Chats.Should().BeEmpty("no suggestion was asked for the assistant without the feature");
    }
}

/// <summary>Speech through the gateway (FR-CHAT-016): a transcription, and a synthesis streamed before it completes.</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class SpeechEndpointsTests : IClassFixture<ChatFeaturesHost>, IDisposable
{
    private readonly ChatFeaturesHost _fixture;

    public SpeechEndpointsTests(ChatFeaturesHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
        fixture.Speech.Reset();
    }

    public void Dispose()
    {
        _fixture.Speech.Release.TrySetResult();
        _fixture.Reset();
    }

    [Fact]
    public async Task A_transcription__returns_the_text()
    {
        using var owner = await _fixture.OwnerAsync();
        var transcriber = new ScriptedSpeechToText().Reply(new Transcript("How much leave do I get?", "en", TimeSpan.FromSeconds(2.5)));
        _fixture.Script.Speech = transcriber;
        using var audio = new ByteArrayContent([1, 2, 3, 4]);
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/webm");

        using var response = await owner.Http.PostAsync(new Uri("api/v1/speech/transcriptions?language=en", UriKind.Relative), audio, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body.ToString());
        (body.GetProperty("text").GetString(), body.GetProperty("language").GetString(), body.GetProperty("durationSeconds").GetDouble()).Should().Be(("How much leave do I get?", "en", 2.5));
        transcriber.RequestCount.Should().Be(1);
    }

    [Fact]
    public async Task A_synthesis__streams_its_first_audio_before_it_completes()
    {
        using var owner = await _fixture.OwnerAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("api/v1/speech/synthesis", UriKind.Relative)) { Content = JsonContent.Create(new { text = "Leave is 25 days." }) };

        using var response = await owner.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
        var first = new byte[3];
        await stream.ReadExactlyAsync(first, TestContext.Current.CancellationToken);
        var completedBeforeRelease = _fixture.Speech.Release.Task.IsCompleted;
        _fixture.Speech.Release.SetResult();
        using var rest = new MemoryStream();
        await stream.CopyToAsync(rest, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("audio/mpeg");
        first.Should().Equal(1, 2, 3);
        completedBeforeRelease.Should().BeFalse("the first audio arrived while the synthesis was still running");
        rest.ToArray().Should().Equal(4, 5);
    }

    [Fact]
    public async Task An_empty_text__and_a_model_that_is_not_a_reference__are_refused()
    {
        using var owner = await _fixture.OwnerAsync();

        var (empty, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/speech/synthesis", new { text = " " });
        var (model, _, _) = await ConversationsHost.SendAsync(owner, HttpMethod.Post, "api/v1/speech/synthesis", new { text = "Hi", model = "not a model" });

        empty.Should().Be(HttpStatusCode.BadRequest);
        model.Should().Be(HttpStatusCode.BadRequest);
    }
}

/// <summary>A question answered by another chat model, as a side-by-side comparison asks (FR-CHAT-018).</summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ModelChoiceTests : IClassFixture<ChatFeaturesHost>, IDisposable
{
    private readonly ChatFeaturesHost _fixture;

    public ModelChoiceTests(ChatFeaturesHost fixture)
    {
        _fixture = fixture;
        fixture.Reset();
    }

    public void Dispose() => _fixture.Reset();

    [Fact]
    public async Task A_message_may_name_its_chat_model__which_must_be_a_reference_to_a_chat_model()
    {
        using var owner = await _fixture.OwnerAsync();
        var assistant = await CompletionsHost.AssistantAsync(owner, new { name = "Compare" });
        _fixture.Answer("Answer from the other model.");

        var (chosen, _, events, body) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "Hello?", chatModel = ConversationsHost.ChatModel, store = false });
        var (malformed, _, _, _) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "Hello?", chatModel = "gpt" });
        var (embedding, _, _, embeddingBody) = await CompletionsHost.StreamAsync(owner, assistant, new { question = "Hello?", chatModel = ConversationsHost.EmbeddingModel });

        chosen.Should().Be(HttpStatusCode.OK, body);
        events.Select(item => item.Name).Should().Contain(CompletionEvents.Completed);
        malformed.Should().Be(HttpStatusCode.BadRequest);
        embedding.Should().Be(HttpStatusCode.UnprocessableEntity, embeddingBody);
    }
}

/// <summary>The parts of the chat's extras that need no model: a web result as a passage, and the follow-up questions in an answer (FR-CHAT-016, FR-CHAT-017).</summary>
[Trait("Category", "Unit")]
public sealed class ChatExtrasTests
{
    [Fact]
    public void A_web_result__is_a_passage_of_its_page_text__or_its_extract_without_one__scored_by_its_provider_or_zero()
    {
        var url = new Uri("https://example.org/leave");

        var withPage = WebKnowledge.Chunk(new WebResult("Leave", url, "Extract.") { Content = "The whole page.", Score = 0.7 });
        var withoutPage = WebKnowledge.Chunk(new WebResult("Leave", url, "Extract.") { Content = " " });

        (withPage.Text, withPage.Relevance, withPage.Kind).Should().Be(("Leave\nThe whole page.", 0.7, "web"));
        (withoutPage.Text, withoutPage.Relevance).Should().Be(("Leave\nExtract.", 0d));
    }

    [Fact]
    public void The_follow_up_questions__are_three_at_most__distinct__1_to_500_characters__and_none_without_a_JSON_object()
    {
        var longest = new string('q', 500);
        var answer = $$"""{"questions": ["", "{{new string('x', 501)}}", "{{longest}}", "A?", "a?", 7, "B?", "C?"]}""";

        RelatedQuestions.Parse(answer).Should().Equal(longest, "A?", "B?");
        RelatedQuestions.Parse("{\"questions\": [\"Only?\"]} trailing").Should().Equal("Only?");
        RelatedQuestions.Parse("} {").Should().BeEmpty();
        RelatedQuestions.Parse("no object }").Should().BeEmpty();
        RelatedQuestions.Parse("{\"other\": []}").Should().BeEmpty();
        RelatedQuestions.Parse(null).Should().BeEmpty();
    }
}

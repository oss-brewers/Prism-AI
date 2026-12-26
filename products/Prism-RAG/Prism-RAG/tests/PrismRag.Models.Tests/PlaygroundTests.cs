using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Client;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Models.Tests;

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class PlaygroundTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<List<ServerEvent>> ChatAsync(PrismRagClient client, string model, string prompt)
    {
        var events = new List<ServerEvent>();
        await foreach (var item in client.PostEventsAsync("/api/v1/models/chat", new Generated.PlaygroundChatRequest { Model = model, Prompt = prompt, System = "Be brief." }, Cancellation))
        {
            events.Add(item);
        }

        return events;
    }

    private static PlaygroundChatEvent Data(ServerEvent item) => JsonSerializer.Deserialize<PlaygroundChatEvent>(item.Data, JsonSerializerOptions.Web)!;

    [Fact]
    public async Task A_test_prompt__streams_the_answer_then_its_usage__and_is_metered_as_the_playground()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["mode"] = "echo" });
        var model = $"{ScriptedModelProvider.ChatModel}@{instance.Name}@{ScriptedModelProvider.ProviderId}";

        var events = await ChatAsync(owner, model, "What is two and two?");

        events.Where(item => item.Event == PlaygroundEvents.Delta).Select(item => Data(item).Text).Should().Equal("You said: ", "What is two and two?");
        events.Select(item => item.Event).TakeLast(2).Should().Equal(PlaygroundEvents.Usage, PlaygroundEvents.Completed);
        events.Select(item => item.Id).Should().Equal(Enumerable.Range(1, events.Count).Select(index => index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        events.Should().OnlyContain(item => Data(item).SchemaVersion == 1);
        Data(events[^1]).FinishReason.Should().Be("stop");
        Data(events[^2]).Usage!.OutputTokens.Should().BeGreaterThan(0);
        Data(events[^2]).Usage!.InputTokens.Should().BeGreaterThan(0);
        await Eventually.BecomesTrueAsync(
            () => Task.FromResult(fixture.Usage.Records.Any(record => record.Source == ModelPlayground.Feature && record.Instance == instance.Name)),
            "the test call is metered under the playground",
            cancellationToken: Cancellation);
    }

    [Fact]
    public async Task A_test_embedding__answers_a_vector_for_each_input_with_its_usage()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var model = $"{ScriptedModelProvider.EmbeddingModel}@{instance.Name}@{ScriptedModelProvider.ProviderId}";

        var answer = await SendAsync<PlaygroundEmbedResponse>(owner, HttpMethod.Post, "api/v1/models/embed", new PlaygroundEmbedRequest(model, ["first", "second"]));

        answer.Model.Should().Be(model);
        answer.Dimensions.Should().Be(64);
        answer.Vectors.Should().HaveCount(2).And.AllSatisfy(vector => vector.Should().HaveCount(64));
        answer.Vectors[0].Should().NotEqual(answer.Vectors[1]);
    }

    [Fact]
    public async Task A_request_that_is_wrong__is_refused_field_by_field()
    {
        using var owner = await fixture.OwnerAsync();

        using var chat = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/chat", new PlaygroundChatRequest("not-a-reference", " ", MaxOutputTokens: 0));
        using var embed = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/embed", new PlaygroundEmbedRequest("m@i@scripted", [.. Enumerable.Repeat("text", ModelPlayground.MaxInputs + 1)], Dimensions: 0));

        chat.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var refused = await chat.Content.ReadAsStringAsync(Cancellation);
        refused.Should().Contain(ModelsErrorCodes.ReferenceInvalid).And.Contain("\"prompt\"").And.Contain("\"maxOutputTokens\"");
        embed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await embed.Content.ReadAsStringAsync(Cancellation)).Should().Contain("\"inputs\"").And.Contain("\"dimensions\"");
    }

    [Fact]
    public async Task A_model_that_cannot_be_resolved_or_a_provider_that_is_down__is_a_problem_before_any_event()
    {
        using var owner = await fixture.OwnerAsync();
        var down = await InstanceAsync(owner, settings: new Dictionary<string, string> { ["mode"] = "down" });

        var unknown = async () => await ChatAsync(owner, $"{ScriptedModelProvider.ChatModel}@nowhere@{ScriptedModelProvider.ProviderId}", "Hello?");
        var failing = async () => await ChatAsync(owner, $"{ScriptedModelProvider.ChatModel}@{down.Name}@{ScriptedModelProvider.ProviderId}", "Hello?");
        using var embedUnknown = await SendRawAsync(owner, HttpMethod.Post, "api/v1/models/embed", new PlaygroundEmbedRequest($"{ScriptedModelProvider.EmbeddingModel}@nowhere@{ScriptedModelProvider.ProviderId}", ["text"]));

        (await unknown.Should().ThrowAsync<Generated.Problem>()).Which.ResponseStatusCode.Should().BeInRange(400, 499);
        var problem = (await failing.Should().ThrowAsync<Generated.Problem>()).Which;
        problem.ResponseStatusCode.Should().Be(503);
        problem.Code.Should().Be(ModelsErrorCodes.ProviderUnavailable);
        ((int)embedUnknown.StatusCode).Should().BeInRange(400, 499);
    }

    [Fact]
    public async Task A_viewer__may_not_use_the_playground()
    {
        using var viewer = await fixture.MemberAsync("viewer");

        using var response = await SendRawAsync(viewer, HttpMethod.Post, "api/v1/models/embed", new PlaygroundEmbedRequest("m@i@scripted", ["text"]));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}

[Trait("Category", "Unit")]
public sealed class PlaygroundStreamTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<string> RunAsync(IResult result)
    {
        var context = new DefaultHttpContext { RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider() };
        using var body = new MemoryStream();
        context.Response.Body = body;
        await result.ExecuteAsync(context);
        return System.Text.Encoding.UTF8.GetString(body.ToArray());
    }

    [Fact]
    public async Task Reasoning_is_kept_apart__and_a_failure_after_the_answer_began_is_an_error_event()
    {
        var playground = new ModelPlayground(new OneClientResolver(new BreakingChatClient()), new FakeTimeProvider());

        var text = await RunAsync(await playground.ChatAsync(new PlaygroundChatRequest("m@i@p", "Hello?"), Cancellation));

        text.Should().Contain("event: reasoning.delta").And.Contain("Thinking.");
        text.Should().Contain("event: content.delta").And.Contain("Half an answer");
        text.Should().Contain("event: error").And.Contain(ModelsErrorCodes.ProviderUnavailable);
        text.Should().NotContain("event: message.completed").And.NotContain("event: usage");
    }

    [Fact]
    public async Task A_resolution_or_provider_failure_before_the_answer__is_a_problem()
    {
        var unresolved = new ModelPlayground(new OneClientResolver(null), new FakeTimeProvider());
        var failing = new ModelPlayground(new OneClientResolver(new ScriptedChatClient().Throw(new ThrottledPortException("busy", TimeSpan.FromSeconds(4)))), new FakeTimeProvider());

        (await RunAsync(await unresolved.ChatAsync(new PlaygroundChatRequest("m@i@p", "Hello?"), Cancellation))).Should().Contain(ModelsErrorCodes.NotConfigured);
        (await RunAsync(await unresolved.EmbedAsync(new PlaygroundEmbedRequest("m@i@p", ["text"]), Cancellation))).Should().Contain(ModelsErrorCodes.NotConfigured);
        (await RunAsync(await failing.ChatAsync(new PlaygroundChatRequest("m@i@p", "Hello?"), Cancellation))).Should().Contain(ModelsErrorCodes.RateLimited);
        (await RunAsync(await new ModelPlayground(new OneClientResolver(null, embeddingFailure: new TimeoutPortException("slow")), new FakeTimeProvider())
            .EmbedAsync(new PlaygroundEmbedRequest("m@i@p", ["text"]), Cancellation))).Should().Contain(ModelsErrorCodes.Timeout);
    }

    [Fact]
    public async Task A_test_rerank__answers_the_documents_best_first_with_its_time()
    {
        var reranker = new ScriptedReranker().Score(0.2, 0.9, 0.5);
        var time = new FakeTimeProvider();
        var playground = new ModelPlayground(new OneClientResolver(null, reranker: reranker), time);

        var text = await RunAsync(await playground.RerankAsync(new PlaygroundRerankRequest("rerank@i@p", "Which is about cats?", ["dogs", "cats", "birds"]), Cancellation));
        var response = JsonSerializer.Deserialize<PlaygroundRerankResponse>(text, JsonSerializerOptions.Web)!;

        response.Model.Should().Be("rerank@i@p");
        response.Results.Select(result => (result.Index, result.Document)).Should().Equal((1, "cats"), (2, "birds"), (0, "dogs"));
        response.Results[0].Score.Should().Be(0.9);
        response.Usage.InputTokens.Should().Be(0);
        reranker.Requests.Single().Query.Should().Be("Which is about cats?");
    }

    [Fact]
    public async Task A_rerank_the_provider_fails__is_a_problem()
    {
        var playground = new ModelPlayground(new OneClientResolver(null, rerankFailure: new TransientPortException("down")), new FakeTimeProvider());
        var unresolved = new ModelPlayground(new OneClientResolver(null), new FakeTimeProvider());

        (await RunAsync(await playground.RerankAsync(new PlaygroundRerankRequest("rerank@i@p", "q", ["d"]), Cancellation))).Should().Contain(ModelsErrorCodes.ProviderUnavailable);
        (await RunAsync(await unresolved.RerankAsync(new PlaygroundRerankRequest("rerank@i@p", "q", ["d"], TopN: 0), Cancellation))).Should().Contain("topN");
    }

    /// <summary>A resolver with one chat client, or none, an embedding generator that fails as told, and a reranker or a failing one.</summary>
    private sealed class OneClientResolver(IChatClient? client, PortException? embeddingFailure = null, IReranker? reranker = null, PortException? rerankFailure = null) : IPlatformModelResolver
    {
        private static readonly ModelResolutionException _unresolved = new(PrismRag.SharedKernel.Error.Unprocessable(ModelsErrorCodes.NotConfigured, "No model."));

        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            client is null ? throw _unresolved : ValueTask.FromResult(client);

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            embeddingFailure is not null ? throw embeddingFailure : throw _unresolved;

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            rerankFailure is not null ? ValueTask.FromResult<IReranker>(new FailingReranker(rerankFailure)) : reranker is null ? throw _unresolved : ValueTask.FromResult(reranker);

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IPlatformModelResolver InWorkspace(PrismRag.SharedKernel.Ids.WorkspaceId workspace) => this;
    }

    /// <summary>A reranker whose provider fails.</summary>
    private sealed class FailingReranker(PortException failure) : IReranker
    {
        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyList<RerankScore>>(failure);
    }

    /// <summary>A model that reasons, begins its answer, and then loses its connection.</summary>
    private sealed class BreakingChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate { Role = ChatRole.Assistant, Contents = [new TextReasoningContent("Thinking."), new TextContent("Half an answer")] };
            throw new TransientPortException("The connection dropped.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

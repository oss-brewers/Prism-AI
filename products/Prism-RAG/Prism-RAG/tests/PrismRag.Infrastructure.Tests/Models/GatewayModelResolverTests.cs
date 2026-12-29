using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Models;
using PrismRag.SharedKernel.Ids;
using Gateway = Prism.Gateway;

namespace PrismRag.Infrastructure.Tests.Models;

/// <summary>The knowledge side's resolver over Prism Gateway (C2.1).</summary>
[Trait("Category", "Unit")]
public sealed class GatewayModelResolverTests
{
    private static readonly TenantId _tenant = TenantId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_member__asks_the_gateway_for_the_ambient_tenant()
    {
        var gateway = new FakeGateway();
        var resolver = Resolver(gateway);

        await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), "openai/gpt-5", Cancellation);
        await resolver.EmbeddingAsync(new ModelUse(ModelFeatures.RetrievalEmbed), "route:embeddings", Cancellation);
        var reranker = await resolver.RerankerAsync(new ModelUse(ModelFeatures.RetrievalRerank), "default:rerank", Cancellation);
        var scores = await reranker.RerankAsync("q", ["a", "b"], new RerankOptions { TopN = 1 }, Cancellation);
        var facts = await resolver.DescribeAsync("route:embeddings", ModelKind.Embedding, Cancellation);

        gateway.Requests.Select(request => request.Tenant).Should().AllBe(_tenant.ToString());
        gateway.Requests.Select(request => request.Target.ToString()).Should().Equal("openai/gpt-5", "route:embeddings", "default:Rerank");
        scores.Should().Equal(new RerankScore(1, 0.9));
        facts.Should().BeEquivalentTo(new { Reference = "openai/text-embedding-3", Kind = ModelKind.Embedding, Dimensions = 1536 }, options => options.ExcludingMissingMembers());
        gateway.Resolved.Should().Equal("route:embeddings");
    }

    [Fact]
    public async Task A_call_without_a_target__takes_its_features_longest_prefix__then_the_kinds_default()
    {
        var gateway = new FakeGateway();
        var resolver = Resolver(gateway, new Dictionary<string, string>
        {
            ["ingestion"] = "route:background",
            ["ingestion.enrich"] = "openai/gpt-5-mini",
        });

        await resolver.ChatAsync(new ModelUse(ModelFeatures.Enrich("keywords")), null, Cancellation);
        await resolver.EmbeddingAsync(new ModelUse(ModelFeatures.IngestionEmbed), null, Cancellation);
        await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), null, Cancellation);
        await resolver.ChatAsync(new ModelUse("ingestionx.other"), null, Cancellation);

        gateway.Requests.Select(request => request.Target.ToString()).Should().Equal("openai/gpt-5-mini", "route:background", "default:Chat", "default:Chat");
    }

    [Fact]
    public async Task A_stored_reference_in_the_platforms_form__is_read_as_connection_and_model()
    {
        var gateway = new FakeGateway();

        await Resolver(gateway).ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), "gpt-4o@main@openai", Cancellation);

        gateway.Requests.Single().Target.Should().Be(new Gateway.ModelTarget.Model(new Gateway.ModelRef("main", "gpt-4o")));
    }

    [Theory]
    [InlineData("not a target")]
    [InlineData("default:speech")]
    public async Task A_target_the_gateway_cannot_serve__is_refused_with_its_code(string target)
    {
        var act = async () => await Resolver(new FakeGateway()).ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), target, Cancellation);

        var refused = (await act.Should().ThrowAsync<ModelUnavailableException>()).Which;
        refused.Code.Should().BeOneOf(ModelErrorCodes.TargetInvalid, ModelErrorCodes.CapabilityMissing);
    }

    [Fact]
    public async Task A_call_outside_a_tenants_scope__is_refused()
    {
        var resolver = new GatewayModelResolver(new FakeGateway(), new FakeGateway(), new Context(null, system: false), new GatewayModelOptions(), NullLogger<GatewayModelResolver>.Instance);

        var act = async () => await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), null, Cancellation);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task The_system_scope__is_the_gateways_system_tenant()
    {
        var gateway = new FakeGateway();
        var resolver = new GatewayModelResolver(gateway, gateway, new Context(null, system: true), new GatewayModelOptions(), NullLogger<GatewayModelResolver>.Instance);

        await resolver.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), null, Cancellation);

        gateway.Requests.Single().Tenant.Should().Be(Gateway.GatewayTenants.System);
    }

    [Fact]
    public async Task The_lane_the_tags_the_capabilities_and_the_deadline__go_with_the_request()
    {
        var gateway = new FakeGateway();
        var deadline = DateTimeOffset.UnixEpoch.AddDays(1);
        var use = new ModelUse(ModelFeatures.IngestionEmbed, "doc_1") { Lane = ModelLane.Background, RunId = "run_1", SessionId = "s_1", UserId = "u_1", Requires = ModelCapabilities.Vision | ModelCapabilities.Tools, Deadline = deadline };

        await Resolver(gateway).ChatAsync(use, null, Cancellation);

        var request = gateway.Requests.Single();
        request.Use.Should().BeEquivalentTo(new { Feature = ModelFeatures.IngestionEmbed, Lane = Gateway.ModelLane.Background });
        request.Use.Tags.Should().BeEquivalentTo(new { ResourceId = "doc_1", RunId = "run_1", SessionId = "s_1", UserId = "u_1" }, options => options.ExcludingMissingMembers());
        request.Requires.Should().Be(Gateway.ModelCapabilities.ImageInput | Gateway.ModelCapabilities.Tools);
        request.Deadline.Should().Be(deadline);
    }

    [Fact]
    public async Task A_refusal_of_the_gateway__passes_with_its_code_and_whether_it_may_pass()
    {
        var gateway = new FakeGateway { Refusal = new Gateway.ModelThrottledException("Slow down.") };

        var act = async () => await Resolver(gateway).ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), null, Cancellation);

        var refused = (await act.Should().ThrowAsync<ModelUnavailableException>()).Which;
        refused.Code.Should().Be(Gateway.GatewayErrorCodes.RateLimited);
        refused.Error.Metadata["retryable"].Should().Be(true);
    }

    [Fact]
    public async Task A_refusal_while_the_model_answers_or_streams__passes_as_the_acquisitions_does()
    {
        var refusal = new Gateway.ModelCapabilityException(new Gateway.ModelRef("simulated", "chat"), Gateway.ModelCapabilities.Streaming);
        var client = await Resolver(new FakeGateway { CallRefusal = refusal }).ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate), null, Cancellation);

        var answer = async () => await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Hello?")], cancellationToken: Cancellation);
        var stream = async () =>
        {
            await foreach (var _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Hello?")], cancellationToken: Cancellation))
            {
            }
        };

        // A stream that has begun ends with a code the answer service turns into an error event, not with the gateway's own exception.
        (await answer.Should().ThrowAsync<ModelUnavailableException>()).Which.Code.Should().Be(Gateway.GatewayErrorCodes.CapabilityMissing);
        (await stream.Should().ThrowAsync<ModelUnavailableException>()).Which.Error.Metadata["retryable"].Should().Be(false);
    }

    [Fact]
    public void A_description_of_the_gateway__keeps_the_window_the_dimensions_and_the_capabilities()
    {
        var described = GatewayModelResolver.Describe(new Gateway.ModelDescriptor(new Gateway.ModelRef("openai", "gpt-5"), Gateway.ModelKind.Chat, Gateway.ModelCapabilities.Streaming | Gateway.ModelCapabilities.ImageInput, ContextWindow: 400_000, MaxOutputTokens: 128_000));

        described.Should().BeEquivalentTo(new { Name = "openai/gpt-5", ContextWindow = 400_000, MaxOutputTokens = 128_000 }, options => options.ExcludingMissingMembers());
        described.Capabilities.Should().Be(ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Vision);
    }

    [Fact]
    public async Task A_kind_without_a_default__is_refused_as_not_configured()
    {
        var gateway = new FakeGateway { NoModels = true };

        var act = async () => await Resolver(gateway).DescribeAsync(null, ModelKind.Embedding, Cancellation);

        (await act.Should().ThrowAsync<ModelUnavailableException>()).Which.Code.Should().Be(ModelErrorCodes.NotConfigured);
    }

    [Fact]
    public async Task ModelKeyTests__a_route_that_changes_its_first_model__is_described_by_the_new_one()
    {
        // The embedding cache keys its vectors by the reference DescribeAsync gives (L03, section 7): a route that moves
        // to another model must not be served the old model's vectors.
        var gateway = new FakeGateway();
        var resolver = Resolver(gateway);

        var before = await resolver.DescribeAsync("route:embeddings", ModelKind.Embedding, Cancellation);
        gateway.EmbeddingModel = "text-embedding-4";
        var after = await resolver.DescribeAsync("route:embeddings", ModelKind.Embedding, Cancellation);

        before.Reference.Should().Be("openai/text-embedding-3");
        after.Reference.Should().Be("openai/text-embedding-4");
    }

    private static GatewayModelResolver Resolver(FakeGateway gateway, Dictionary<string, string>? features = null) =>
        new(gateway, gateway, new Context(_tenant, system: false), new GatewayModelOptions { Features = features ?? [] }, NullLogger<GatewayModelResolver>.Instance);

    private sealed class Context(TenantId? tenant, bool system) : IKnowledgeContext
    {
        public TenantId? Current => tenant;

        public string? User => null;

        public bool IsSystem => system;

        public KnowledgePrincipal? Principal => null;
    }

    private sealed class FakeGateway : Gateway.IModelGateway, Gateway.IModelCatalogue
    {
        public List<Gateway.ModelRequest> Requests { get; } = [];

        public List<string> Resolved { get; } = [];

        public Gateway.ModelException? Refusal { get; init; }

        public Gateway.ModelException? CallRefusal { get; init; }

        public string EmbeddingModel { get; set; } = "text-embedding-3";

        public bool NoModels { get; init; }

        public ValueTask<IChatClient> GetChatClientAsync(Gateway.ModelRequest request, CancellationToken ct) => Answer<IChatClient>(request, CallRefusal is { } refusal ? new RefusingChat(refusal) : new NoChat());

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(Gateway.ModelRequest request, CancellationToken ct) =>
            Answer<IEmbeddingGenerator<string, Embedding<float>>>(request, null!);

        public ValueTask<Gateway.IReranker> GetRerankerAsync(Gateway.ModelRequest request, CancellationToken ct) => Answer<Gateway.IReranker>(request, new Reranker());

        public ValueTask<Gateway.ModelDescriptor> DescribeAsync(string tenant, Gateway.ModelRef model, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<Gateway.ModelDescriptor>> ListModelsAsync(string tenant, string connection, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<Gateway.ResolvedRoute> ResolveAsync(string tenant, Gateway.ModelTarget target, IReadOnlyList<Gateway.ModelRef> fallbacks, CancellationToken ct)
        {
            Resolved.Add(target.ToString()!);
            return NoModels ? ValueTask.FromResult(new Gateway.ResolvedRoute([])) : ValueTask.FromResult(new Gateway.ResolvedRoute([new Gateway.ModelDescriptor(new Gateway.ModelRef("openai", EmbeddingModel), Gateway.ModelKind.Embedding, Gateway.ModelCapabilities.None, EmbeddingDimensions: 1536)]));
        }

        public Gateway.ITokenCounter GetTokenCounter(Gateway.ModelDescriptor model) => throw new NotSupportedException();

        public decimal? EstimateCost(Gateway.ModelDescriptor model, long inputTokens, long outputTokens) => null;

        private ValueTask<T> Answer<T>(Gateway.ModelRequest request, T value)
        {
            Requests.Add(request);
            return Refusal is { } refusal ? ValueTask.FromException<T>(refusal) : ValueTask.FromResult(value);
        }

        private sealed class Reranker : Gateway.IReranker
        {
            public ValueTask<Gateway.RerankResponse> RerankAsync(string query, IReadOnlyList<string> documents, int? topN, CancellationToken ct) =>
                ValueTask.FromResult(new Gateway.RerankResponse { Results = [new Gateway.RerankResult(1, 0.9)] });
        }

        private sealed class RefusingChat(Gateway.ModelException refusal) : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => Task.FromException<ChatResponse>(refusal);

            public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "Hel");
                await Task.Yield();
                throw refusal;
            }

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }

        private sealed class NoChat : IChatClient
        {
            public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public object? GetService(Type serviceType, object? serviceKey = null) => null;

            public void Dispose()
            {
            }
        }
    }
}

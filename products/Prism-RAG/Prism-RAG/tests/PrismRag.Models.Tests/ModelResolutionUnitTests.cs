using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Application;
using PrismRag.Models.Contracts;
using PrismRag.Models.Domain;
using PrismRag.Models.Gateway;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Models.Tests;

[Trait("Category", "Unit")]
public sealed class ModelClientCacheTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New(IdFactory.System);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));

    private static ModelClientKey Key(Guid instance, int version = 1, string model = "m", ModelCapabilities kind = ModelCapabilities.Chat) => new(_workspace, instance, model, version, kind);

    [Fact]
    public void The_same_key__returns_the_same_client()
    {
        using var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var made = 0;

        var first = cache.GetOrCreate(Key(instance), () => new Client(++made));
        var second = cache.GetOrCreate(Key(instance), () => new Client(++made));
        var embedding = cache.GetOrCreate(Key(instance, kind: ModelCapabilities.Embedding), () => new Client(++made));

        second.Should().BeSameAs(first);
        embedding.Should().NotBeSameAs(first, "each kind of client is kept apart");
        made.Should().Be(2);
        cache.CountOf(instance).Should().Be(2);
    }

    [Fact]
    public void A_new_credential_version__makes_a_new_client_and_disposes_the_old_ones()
    {
        using var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var other = IdFactory.System.NewGuid();
        var old = cache.GetOrCreate(Key(instance), () => new Client(1));
        var oldEmbedding = cache.GetOrCreate(Key(instance, kind: ModelCapabilities.Embedding), () => new Client(2));
        var untouched = cache.GetOrCreate(Key(other), () => new Client(3));

        var renewed = cache.GetOrCreate(Key(instance, version: 2), () => new Client(4));

        renewed.Should().NotBeSameAs(old);
        old.Disposed.Should().BeTrue();
        oldEmbedding.Disposed.Should().BeTrue("every client of the old version is out of date");
        untouched.Disposed.Should().BeFalse("another instance is not affected");
        cache.CountOf(instance).Should().Be(1);
    }

    [Fact]
    public void An_older_version_asked_for_late__does_not_drop_the_newer_client()
    {
        using var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var newer = cache.GetOrCreate(Key(instance, version: 2), () => new Client(1));

        cache.GetOrCreate(Key(instance, version: 1), () => new Client(2));

        newer.Disposed.Should().BeFalse();
    }

    [Fact]
    public async Task The_changed_instance_event__invalidates_its_clients()
    {
        using var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var client = cache.GetOrCreate(Key(instance), () => new Client(1));
        var mapped = new ModelsEventMapper().Map(new InstanceClientsChanged(instance, _workspace, "acme", "main", 2, Deleted: false, _time.GetUtcNow())).Single();

        var handled = await new ModelClientCacheInvalidator(cache).HandleAsync((ProviderInstanceChanged)mapped.Payload, null!, TestContext.Current.CancellationToken);

        handled.IsSuccess.Should().BeTrue();
        mapped.Type.Should().Be(ProviderInstanceChanged.EventType);
        mapped.Workspace.Should().Be(_workspace, "the event is published in the instance's workspace");
        client.Disposed.Should().BeTrue();
        cache.CountOf(instance).Should().Be(0);
        cache.GetOrCreate(Key(instance), () => new Client(2)).Should().NotBeSameAs(client);
    }

    [Fact]
    public void A_client__expires_after_it_is_not_used_for_the_sliding_period()
    {
        using var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var client = cache.GetOrCreate(Key(instance), () => new Client(1));

        _time.Advance(ModelClientCache.SlidingExpiry - TimeSpan.FromMinutes(1));
        cache.GetOrCreate(Key(instance), () => new Client(2)).Should().BeSameAs(client, "a use renews the period");
        _time.Advance(ModelClientCache.SlidingExpiry - TimeSpan.FromMinutes(1));
        cache.GetOrCreate(Key(instance), () => new Client(3)).Should().BeSameAs(client);
        _time.Advance(ModelClientCache.SlidingExpiry);

        var renewed = cache.GetOrCreate(Key(instance), () => new Client(4));
        renewed.Should().NotBeSameAs(client);
        client.Disposed.Should().BeTrue();
    }

    [Fact]
    public void Disposing_the_cache__disposes_every_client__and_a_failed_make_keeps_nothing()
    {
        var cache = new ModelClientCache(_time);
        var instance = IdFactory.System.NewGuid();
        var client = cache.GetOrCreate(Key(instance), () => new Client(1));
        var failing = () => cache.GetOrCreate<Client>(Key(instance, model: "broken"), () => throw new InvalidOperationException("no"));
        failing.Should().Throw<InvalidOperationException>();
        cache.CountOf(instance).Should().Be(1);

        cache.Dispose();
        cache.Dispose();

        client.Disposed.Should().BeTrue();
        var afterwards = () => cache.GetOrCreate(Key(instance), () => new Client(2));
        afterwards.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public async Task A_client_handed_out__leaves_the_cached_one_open_when_disposed()
    {
        using var inner = new RecordingChatClient();
        using var generator = new RecordingGenerator();
        using var channel = GatewayKit.Channel();
        var embeddingBuilder = new EmbeddingPipelineBuilder(new RateLimiterRegistry(_time), GatewayKit.Options(), Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance, _time);
        var pipelines = new ChatPipelines(inner, GatewayKit.ChatBuilder(_time), GatewayKit.Spec());
        var embeddingPipelines = new EmbeddingPipelines(generator, embeddingBuilder, GatewayKit.Spec());
        var chat = new UsageMeteringChatClient(new ChatPipelineSelector(pipelines, ModelLane.Interactive, capture: false), GatewayKit.Context(), channel, _time);
        var embeddings = new UsageMeteringEmbeddingGenerator(new EmbeddingPipelineSelector(embeddingPipelines, ModelLane.Background, capture: false), GatewayKit.Context(), channel, _time);

        var answer = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: TestContext.Current.CancellationToken);
        var streamed = await chat.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")], cancellationToken: TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        var vectors = await embeddings.GenerateAsync(["a"], cancellationToken: TestContext.Current.CancellationToken);
        chat.Dispose();
        embeddings.Dispose();

        answer.Text.Should().Be("hello");
        streamed.Should().ContainSingle();
        vectors.Should().ContainSingle();
        inner.Disposed.Should().BeFalse();
        generator.Disposed.Should().BeFalse();
        chat.GetService(typeof(RecordingChatClient)).Should().BeSameAs(inner);
        embeddings.GetService(typeof(EmbeddingPipelineSelector)).Should().BeOfType<EmbeddingPipelineSelector>();
        embeddings.GetService(typeof(RecordingGenerator)).Should().BeSameAs(generator);

        pipelines.Dispose();
        embeddingPipelines.Dispose();
        inner.Disposed.Should().BeTrue("the cache entry closes the provider client");
        generator.Disposed.Should().BeTrue();
    }

    private sealed class Client(int number) : IDisposable
    {
        public int Number { get; } = number;

        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }

    private sealed class RecordingChatClient : IChatClient
    {
        public bool Disposed { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hello")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "hello");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose() => Disposed = true;
    }

    private sealed class RecordingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public bool Disposed { get; private set; }

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>([new Embedding<float>(new float[] { 1f })]));

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose() => Disposed = true;
    }
}

[Trait("Category", "Unit")]
public sealed class ModelSelectionRulesTests
{
    private static readonly ModelRef _named = ModelRef.Parse("named@main@acme");
    private static readonly ModelRef _workspace = ModelRef.Parse("workspace@main@acme");
    private static readonly ModelRef _platform = ModelRef.Parse("platform@main@acme");

    [Fact]
    public void The_named_model__comes_first() =>
        ModelSelectionRules.Select(_named, _workspace, _platform, "chat").Value.Should().Be(_named);

    [Fact]
    public void Without_a_name__the_workspace_default_applies() =>
        ModelSelectionRules.Select(null, _workspace, _platform, "chat").Value.Should().Be(_workspace);

    [Fact]
    public void Without_a_workspace_default__the_platform_default_applies() =>
        ModelSelectionRules.Select(null, null, _platform, "chat").Value.Should().Be(_platform);

    [Fact]
    public void Without_any__the_feature_is_told_no_model_is_configured()
    {
        var selected = ModelSelectionRules.Select(null, null, null, "embedding");

        selected.IsFailure.Should().BeTrue();
        selected.Error.Code.Should().Be(ModelsErrorCodes.NotConfigured);
        selected.Error.Message.Should().Contain("embedding");
    }

    [Fact]
    public void A_resolution_failure__carries_its_error()
    {
        var error = SharedKernel.Error.NotFound(ModelsErrorCodes.ModelNotFound, "No such model.");

        new ModelResolutionException(error).Error.Should().Be(error);
        new ModelResolutionException(error).Message.Should().Be("No such model.");
        new ModelResolutionException().Error.Code.Should().Be(ModelsErrorCodes.ProviderUnavailable);
        new ModelResolutionException("Down.").Error.Message.Should().Be("Down.");
        new ModelResolutionException("Down.", new HttpRequestException()).InnerException.Should().BeOfType<HttpRequestException>();
        var missing = () => new ModelResolutionException((SharedKernel.Error)null!);
        missing.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void A_use__may_need_more_than_the_kind_of_client() =>
        new ModelUse("chat") { Requires = ModelCapabilities.Vision }.Requires.Should().Be(ModelCapabilities.Vision);
}

using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Models.Contracts;
using PrismRag.Models.Gateway;
using PrismRag.Testing.Models;

namespace PrismRag.Models.Tests;

/// <summary>
/// The provider and model the telemetry of every model call names (NFR-OBS-003): the provider's own metadata when it
/// gives them, else the instance's; and what a model group's client offers as a service.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GatewayMetadataTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public void Chat_metadata__fills_in_what_the_provider_leaves_out__and_keeps_what_it_says()
    {
        using var silent = new ScriptedChatClient();
        using var speaking = new DescribedChat(new ChatClientMetadata("vendor", new Uri("https://vendor.example.test"), "vendor-model"));
        using var blank = new DescribedChat(new ChatClientMetadata(string.Empty, null, string.Empty));
        using var filled = new ModelMetadataChatClient(silent, "scripted", "scripted-chat");
        using var kept = new ModelMetadataChatClient(speaking, "scripted", "scripted-chat");
        using var blanks = new ModelMetadataChatClient(blank, "scripted", "scripted-chat");

        var fromInstance = (ChatClientMetadata)filled.GetService(typeof(ChatClientMetadata))!;
        var fromProvider = (ChatClientMetadata)kept.GetService(typeof(ChatClientMetadata))!;
        var fromBlanks = (ChatClientMetadata)blanks.GetService(typeof(ChatClientMetadata))!;

        (fromInstance.ProviderName, fromInstance.DefaultModelId, fromInstance.ProviderUri).Should().Be(("scripted", "scripted-chat", (Uri?)null));
        (fromProvider.ProviderName, fromProvider.DefaultModelId).Should().Be(("vendor", "vendor-model"));
        fromProvider.ProviderUri.Should().Be(new Uri("https://vendor.example.test"));
        (fromBlanks.ProviderName, fromBlanks.DefaultModelId).Should().Be(("scripted", "scripted-chat"));
        filled.GetService(typeof(ChatClientMetadata), "keyed").Should().BeNull("a keyed request goes to the inner client");
        filled.GetService(typeof(ScriptedChatClient)).Should().BeSameAs(silent);
    }

    [Fact]
    public void Embedding_metadata__fills_in_what_the_provider_leaves_out__and_keeps_what_it_says()
    {
        using var silent = new HashEmbeddingGenerator(8);
        using var speaking = new DescribedGenerator(new EmbeddingGeneratorMetadata("vendor", new Uri("https://vendor.example.test"), "vendor-embed", 1536));
        using var filled = new ModelMetadataEmbeddingGenerator(silent, "scripted", "scripted-embed");
        using var kept = new ModelMetadataEmbeddingGenerator(speaking, "scripted", "scripted-embed");

        var fromInstance = (EmbeddingGeneratorMetadata)filled.GetService(typeof(EmbeddingGeneratorMetadata))!;
        var fromProvider = (EmbeddingGeneratorMetadata)kept.GetService(typeof(EmbeddingGeneratorMetadata))!;

        (fromInstance.ProviderName, fromInstance.DefaultModelId, fromInstance.DefaultModelDimensions).Should().Be(("scripted", "scripted-embed", (int?)null));
        (fromProvider.ProviderName, fromProvider.DefaultModelId, fromProvider.DefaultModelDimensions).Should().Be(("vendor", "vendor-embed", (int?)1536));
        filled.GetService(typeof(EmbeddingGeneratorMetadata), "keyed").Should().BeNull();
        filled.GetService(typeof(HashEmbeddingGenerator)).Should().BeSameAs(silent);
    }

    [Fact]
    public async Task Group__asks_with_a_history_given_as_any_sequence__and_offers_itself_and_its_metadata_only()
    {
        using var member = new ScriptedChatClient().Reply("Answered.");
        using var group = new ModelGroupFailoverChatClient(ModelRef.ForGroup("support"), [(new ModelRef("m", "i", "p"), member)]);

        var response = await group.GetResponseAsync(Messages("Hello."), cancellationToken: Cancellation);

        response.Text.Should().Be("Answered.");
        group.GetService(typeof(IChatClient)).Should().BeSameAs(group);
        group.GetService(typeof(ChatClientMetadata), "keyed").Should().BeNull();
        group.GetService(typeof(string)).Should().BeNull();
    }

    [Fact]
    public async Task Group__a_stream_whose_last_member_fails_before_it_begins__throws_that_failure()
    {
        using var first = new ScriptedChatClient().Throw(new TransientPortException("down"));
        using var last = new ScriptedChatClient().Throw(new AuthenticationPortException("refused"));
        using var group = new ModelGroupFailoverChatClient(ModelRef.ForGroup("support"), [(new ModelRef("a", "i", "p"), first), (new ModelRef("b", "i", "p"), last)]);

        var streaming = async () => await group.GetStreamingResponseAsync(Messages("Hello."), cancellationToken: Cancellation).ToListAsync(Cancellation);

        await streaming.Should().ThrowAsync<AuthenticationPortException>();
    }

    private static IEnumerable<ChatMessage> Messages(string text)
    {
        yield return new ChatMessage(ChatRole.User, text);
    }

    /// <summary>A chat client that describes itself as a provider's client does.</summary>
    private sealed class DescribedChat(ChatClientMetadata metadata) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Described.")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? metadata : null;

        public void Dispose()
        {
        }
    }

    /// <summary>An embedding generator that describes itself as a provider's does.</summary>
    private sealed class DescribedGenerator(EmbeddingGeneratorMetadata metadata) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(EmbeddingGeneratorMetadata) ? metadata : null;

        public void Dispose()
        {
        }
    }
}

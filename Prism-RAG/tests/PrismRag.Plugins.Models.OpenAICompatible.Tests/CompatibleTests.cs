using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Plugins.Models.OpenAI.Tests;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.OpenAICompatible.Tests;

/// <summary>A scripted compatible endpoint, the plugin, and an instance with the settings given.</summary>
public sealed class CompatibleScript : IDisposable
{
    public CompatibleScript(Dictionary<string, string>? settings = null, string? reasoningTag = null, bool withKey = true, int timeoutSeconds = 30)
    {
        Wire = new OpenAIWire(Server, "/v1", reasoningTag);
        Plugin = new OpenAICompatibleProviderPlugin(new OpenAIConnection(Secrets));
        var all = new Dictionary<string, string>(settings ?? []) { [OpenAIConnection.TimeoutSetting] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        Instance = new ProviderInstance
        {
            Id = "compatible-scripted",
            ProviderId = OpenAICompatibleProviderPlugin.ProviderId,
            Endpoint = new Uri(Server.Address, "/v1"),
            Settings = all,
            Credential = withKey ? Secrets.StoreAsync(SecretScope.Platform, "compatible-key", "local-key", CancellationToken.None).GetAwaiter().GetResult() : null,
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public OpenAIWire Wire { get; }

    public OpenAICompatibleProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    public ModelDescriptor Chat => new("local-chat", CompatibleQuirks.Of(Instance).ChatCapabilities | ModelCapabilities.Vision);

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

/// <summary>The kit with every quirk at its default: tools and JSON schemas on, usage at the end of streams, no inline reasoning.</summary>
public sealed class PlainChatFixture : ChatModelFixture
{
    private readonly CompatibleScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => _script.Chat;

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>The kit with the quirks on: no tools, no JSON schemas, reasoning inline between <c>think</c> tags, and no key.</summary>
public sealed class QuirkyChatFixture : ChatModelFixture
{
    private readonly CompatibleScript _script = new(new() { ["supportsTools"] = "false", ["supportsJsonSchema"] = "false", ["reasoningTagStyle"] = "think" }, reasoningTag: "think", withKey: false, timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => _script.Chat;

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class CompatibleEmbeddingFixture : EmbeddingModelFixture
{
    private readonly CompatibleScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => new("local-embed", ModelCapabilities.Embedding, EmbeddingDimensions: 8, SelectableDimensions: [4]);

    public override IEmbeddingWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class CompatibleChatConformance(PlainChatFixture fixture) : ChatModelConformanceTests<PlainChatFixture>(fixture), IClassFixture<PlainChatFixture>;

[Trait("Category", "Conformance")]
public sealed class CompatibleQuirkyChatConformance(QuirkyChatFixture fixture) : ChatModelConformanceTests<QuirkyChatFixture>(fixture), IClassFixture<QuirkyChatFixture>;

[Trait("Category", "Conformance")]
public sealed class CompatibleEmbeddingConformance(CompatibleEmbeddingFixture fixture) : EmbeddingModelConformanceTests<CompatibleEmbeddingFixture>(fixture), IClassFixture<CompatibleEmbeddingFixture>;

[Trait("Category", "Unit")]
public sealed class QuirksTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_tools__the_listed_models_cannot_call_them()
    {
        using var script = new CompatibleScript(new() { ["supportsTools"] = "false", ["supportsJsonSchema"] = "false" });
        script.Wire.ModelList("llama-3.1-8b", "nomic-embed-text");

        var listed = await script.Plugin.ListModelsAsync(script.Instance, Cancellation);

        var chat = listed.Single(model => model.Name == "llama-3.1-8b").Capabilities;
        chat.Supports(ModelCapabilities.Chat | ModelCapabilities.Streaming).Should().BeTrue();
        chat.HasFlag(ModelCapabilities.Tools).Should().BeFalse();
        chat.HasFlag(ModelCapabilities.StructuredOutput).Should().BeFalse();
        listed.Single(model => model.Name == "nomic-embed-text").Capabilities.Should().Be(ModelCapabilities.Embedding);
    }

    [Fact]
    public async Task By_default__a_listed_chat_model_can_call_tools_and_keep_to_a_schema()
    {
        using var script = new CompatibleScript();
        script.Wire.ModelList("qwen2.5");

        var listed = await script.Plugin.ListModelsAsync(script.Instance, Cancellation);

        listed.Single().Capabilities.Supports(ModelCapabilities.Tools | ModelCapabilities.StructuredOutput).Should().BeTrue();
        listed.Single().Capabilities.HasFlag(ModelCapabilities.Reasoning).Should().BeFalse();
    }

    [Fact]
    public async Task Without_stream_usage__the_request_asks_for_none__and_the_usage_is_estimated_and_flagged_approximate()
    {
        using var script = new CompatibleScript(new() { ["streamUsage"] = "false" });
        script.Server.Enqueue("/v1/chat/completions", new ScriptedHttpResponse(200, ProviderHttpScript.EventStream(
        [
            """{"id":"c","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"Twelve chars"},"finish_reason":null}]}""",
            """{"id":"c","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""",
            "[DONE]",
        ]), "text/event-stream"));
        using var client = script.Plugin.CreateChatClient(script.Instance, script.Chat);

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync("Say twelve chars.", cancellationToken: Cancellation))
        {
            updates.Add(update);
        }

        var usage = updates.SelectMany(update => update.Contents).OfType<UsageContent>().Should().ContainSingle().Subject.Details;
        usage.OutputTokenCount.Should().Be(4);
        usage.InputTokenCount.Should().Be(6);
        usage.AdditionalCounts![OpenAICompatibleProviderPlugin.ApproximateUsage].Should().Be(1);
        script.Server.Requests.Single().Body.Should().NotContain("stream_options");
    }

    [Fact]
    public async Task Inline_reasoning__is_split_from_the_answer__across_the_chunks_of_a_stream()
    {
        using var script = new CompatibleScript(new() { ["reasoningTagStyle"] = "reasoning" }, reasoningTag: "reasoning");
        script.Wire.Stream(["<reas", "oning>Add them.</reaso", "ning>Fo", "ur."], 5, 6);
        using var client = script.Plugin.CreateChatClient(script.Instance, script.Chat);

        var contents = new List<AIContent>();
        await foreach (var update in client.GetStreamingResponseAsync("Two and two?", cancellationToken: Cancellation))
        {
            contents.AddRange(update.Contents);
        }

        string.Concat(contents.OfType<TextReasoningContent>().Select(content => content.Text)).Should().Be("Add them.");
        string.Concat(contents.OfType<TextContent>().Select(content => content.Text)).Should().Be("Four.");
        script.Chat.Capabilities.HasFlag(ModelCapabilities.Reasoning).Should().BeTrue();
    }

    [Fact]
    public async Task An_endpoint_without_a_listing__leaves_the_models_to_be_added_by_hand()
    {
        using var script = new CompatibleScript();
        script.Wire.ModelListError(404);
        script.Wire.ModelListError(500);

        var listing = () => script.Plugin.ListModelsAsync(script.Instance, Cancellation);

        await listing.Should().ThrowAsync<NotSupportedException>();
        await listing.Should().ThrowAsync<TransientPortException>("an endpoint that fails is not one without a listing");
    }

    [Fact]
    public async Task An_instance_without_a_base_url__is_told_to_enter_one()
    {
        using var script = new CompatibleScript();
        var instance = script.Instance with { Endpoint = null };

        var check = await script.Plugin.CheckConnectionAsync(instance, Cancellation);
        var creating = () => script.Plugin.CreateChatClient(instance, script.Chat);
        var listing = () => script.Plugin.ListModelsAsync(instance, Cancellation);

        check.Succeeded.Should().BeFalse();
        check.Message.Should().Contain("base URL");
        creating.Should().Throw<PermanentPortException>();
        await listing.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task A_connection_check__passes_with_a_listing()
    {
        using var script = new CompatibleScript();
        script.Wire.ModelList("local-chat");

        (await script.Plugin.CheckConnectionAsync(script.Instance, Cancellation)).Succeeded.Should().BeTrue();
        script.Plugin.Descriptor.Id.Should().Be("openai-compatible");
        new ModelsOpenAICompatiblePlugin().Manifest.Id.Should().Be(ModelsOpenAICompatiblePlugin.PluginId);
    }
}

using System.Globalization;
using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.Anthropic.Tests;

/// <summary>The scripted Messages API, the plugin, and an instance on it with its key in an in-memory secret store.</summary>
public sealed class AnthropicScript : IDisposable
{
    /// <summary>The key the instance holds, built so that it does not look like a real one.</summary>
    public static readonly string Key = "key-" + "anthropic-test-only";

    public AnthropicScript(int timeoutSeconds = 30, IReadOnlyDictionary<string, string>? settings = null)
    {
        Wire = new AnthropicWire(Server);
        Plugin = new AnthropicProviderPlugin(Secrets);
        var all = new Dictionary<string, string>(settings ?? new Dictionary<string, string>()) { ["timeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture) };
        Instance = new ProviderInstance
        {
            Id = "anthropic-scripted",
            ProviderId = AnthropicProviderPlugin.ProviderId,
            Endpoint = Server.Address,
            Settings = all,
            Credential = Secrets.StoreAsync(SecretScope.Platform, "anthropic-key", Key, CancellationToken.None).GetAwaiter().GetResult(),
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public AnthropicWire Wire { get; }

    public AnthropicProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    /// <summary>A chat model as the listing describes one.</summary>
    public static ModelDescriptor ChatModel { get; } = new(
        "scripted-chat",
        ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision | ModelCapabilities.Reasoning,
        ContextWindow: 200_000,
        MaxOutputTokens: 4096);

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class AnthropicChatFixture : ChatModelFixture
{
    private readonly AnthropicScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => AnthropicScript.ChatModel;

    public override IChatWire Wire => _script.Wire;

    // The SDK's messages have no temperature or nucleus sampling value to send.
    public override bool SamplingParameters => false;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class AnthropicChatConformance(AnthropicChatFixture fixture) : ChatModelConformanceTests<AnthropicChatFixture>(fixture), IClassFixture<AnthropicChatFixture>;

[Trait("Category", "Unit")]
public sealed class AnthropicProviderPluginTests : IDisposable
{
    private readonly AnthropicScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task The_models__are_listed_with_what_the_listing_says_they_can_do()
    {
        _script.Wire.Models([AnthropicWire.Model("model-b", 200_000, 64_000, images: true, thinking: true), AnthropicWire.Model("model-a", images: false, thinking: false)], hasMore: true);
        _script.Wire.Models([AnthropicWire.Model("model-c")]);

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Select(model => model.Name).Should().Equal("model-a", "model-b", "model-c");
        var full = listed.Single(model => model.Name == "model-b");
        full.Capabilities.Should().Be(AnthropicScript.ChatModel.Capabilities);
        full.ContextWindow.Should().Be(200_000);
        full.MaxOutputTokens.Should().Be(64_000);
        var plain = listed.Single(model => model.Name == "model-a");
        plain.Capabilities.HasFlag(ModelCapabilities.Vision).Should().BeFalse();
        plain.Capabilities.HasFlag(ModelCapabilities.Reasoning).Should().BeFalse();
        plain.Capabilities.HasFlag(ModelCapabilities.Tools).Should().BeTrue();
        listed.Single(model => model.Name == "model-c").Capabilities.Should().Be(AnthropicScript.ChatModel.Capabilities, "a listing that says nothing of a model's capabilities leaves them all");
        _script.Wire.Received.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_key__goes_in_its_own_header_and_never_as_the_placeholder()
    {
        _script.Wire.Models([AnthropicWire.Model("model-a")]);

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        check.Succeeded.Should().BeTrue();
        var headers = _script.Wire.Received.Single().Headers;
        headers["x-api-key"].Should().Be(AnthropicScript.Key);
        headers.Should().NotContainKey("Authorization");
    }

    [Fact]
    public async Task A_refused_key__fails_the_check_with_the_providers_words()
    {
        _script.Server.Enqueue(AnthropicWire.ModelsPath, new ScriptedHttpResponse(401, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}"""));

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        check.Succeeded.Should().BeFalse();
        check.Message.Should().Contain("refused the credentials").And.Contain("invalid x-api-key");
    }

    [Fact]
    public async Task An_unreachable_endpoint__is_a_transient_failure()
    {
        var instance = _script.Instance with { Endpoint = new Uri("http://127.0.0.1:1") };

        var listing = () => _script.Plugin.ListModelsAsync(instance, Cancellation);

        await listing.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task An_overloaded_provider__is_a_transient_failure()
    {
        _script.Wire.Error(529);
        using var client = _script.Plugin.CreateChatClient(_script.Instance, AnthropicScript.ChatModel);

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task The_model_and_its_output_limit__are_sent()
    {
        _script.Wire.Text("Fine.", 3, 1);
        using var client = _script.Plugin.CreateChatClient(_script.Instance, AnthropicScript.ChatModel);

        await client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        var body = _script.Wire.Received.Single().Body;
        body.Should().Contain("\"model\":\"scripted-chat\"").And.Contain("\"max_tokens\":4096");
    }

    [Fact]
    public void The_plugin__registers_the_provider()
    {
        var builder = Substitute.For<IPluginBuilder>();

        new ModelsAnthropicPlugin().Register(builder);

        builder.Received(1).AddModelProvider<AnthropicProviderPlugin>();
        new ModelsAnthropicPlugin().Manifest.Id.Should().Be(ModelsAnthropicPlugin.PluginId);
        _script.Plugin.Descriptor.Id.Should().Be("anthropic");
    }
}

/// <summary>
/// One chat call against the real API (the Live tier: run by hand or on a schedule, never in a merge). It runs only when
/// <c>PRISM_RAG_LIVE_ANTHROPIC_API_KEY</c> holds a key, and takes the first model the account lists, or the one
/// <c>PRISM_RAG_LIVE_ANTHROPIC_MODEL</c> names.
/// </summary>
[Trait("Category", "Live")]
public sealed class AnthropicLiveSmokeTests : IDisposable
{
    private const string KeyVariable = "PRISM_RAG_LIVE_ANTHROPIC_API_KEY";

    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    [Fact]
    public async Task A_chat_call__answers()
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(key), $"{KeyVariable} holds no key.");
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "live-anthropic", key!, Cancellation);
        var plugin = new AnthropicProviderPlugin(_secrets);
        var instance = new ProviderInstance { Id = "live", ProviderId = AnthropicProviderPlugin.ProviderId, Credential = credential };
        var models = await plugin.ListModelsAsync(instance, Cancellation);
        var named = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_ANTHROPIC_MODEL");
        var model = models.FirstOrDefault(candidate => candidate.Name == named) ?? models[0];
        using var client = plugin.CreateChatClient(instance, model);

        var response = await client.GetResponseAsync("Answer with the single word: ready.", new ChatOptions { MaxOutputTokens = 16 }, Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.Usage!.OutputTokenCount.Should().BeGreaterThan(0);
    }
}


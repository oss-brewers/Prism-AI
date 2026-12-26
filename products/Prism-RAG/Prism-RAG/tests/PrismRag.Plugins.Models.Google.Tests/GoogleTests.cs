using System.Globalization;
using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.Google.Tests;

/// <summary>The scripted Gemini API, the plugin, and an instance on it with its key in an in-memory secret store.</summary>
public sealed class GoogleScript : IDisposable
{
    /// <summary>The key the instance holds, built so that it does not look like a real one.</summary>
    public static readonly string Key = "key-" + "google-test-only";

    public GoogleScript(int timeoutSeconds = 30)
    {
        Wire = new GoogleWire(Server);
        Plugin = new GoogleProviderPlugin(Secrets);
        Instance = new ProviderInstance
        {
            Id = "google-scripted",
            ProviderId = GoogleProviderPlugin.ProviderId,
            Endpoint = Server.Address,
            Settings = new Dictionary<string, string> { ["timeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture) },
            Credential = Secrets.StoreAsync(SecretScope.Platform, "google-key", Key, CancellationToken.None).GetAwaiter().GetResult(),
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public GoogleWire Wire { get; }

    public GoogleProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    /// <summary>A chat model as the listing describes one that thinks.</summary>
    public static ModelDescriptor ChatModel { get; } = new(
        "scripted-chat",
        ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision | ModelCapabilities.Reasoning,
        ContextWindow: 1_048_576,
        MaxOutputTokens: 65_536);

    /// <summary>An embedding model with widths to choose from.</summary>
    public static ModelDescriptor EmbeddingModel { get; } = new("scripted-embed", ModelCapabilities.Embedding, EmbeddingDimensions: 8, SelectableDimensions: [4, 8]);

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class GoogleChatFixture : ChatModelFixture
{
    private readonly GoogleScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => GoogleScript.ChatModel;

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class GoogleEmbeddingFixture : EmbeddingModelFixture
{
    private readonly GoogleScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => GoogleScript.EmbeddingModel;

    public override IEmbeddingWire Wire => _script.Wire;

    // The Gemini API's answer to an embedding request says nothing of tokens.
    public override bool ReportsUsage => false;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class GoogleChatConformance(GoogleChatFixture fixture) : ChatModelConformanceTests<GoogleChatFixture>(fixture), IClassFixture<GoogleChatFixture>;

[Trait("Category", "Conformance")]
public sealed class GoogleEmbeddingConformance(GoogleEmbeddingFixture fixture) : EmbeddingModelConformanceTests<GoogleEmbeddingFixture>(fixture), IClassFixture<GoogleEmbeddingFixture>;

[Trait("Category", "Unit")]
public sealed class GoogleProviderPluginTests : IDisposable
{
    private readonly GoogleScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task The_models__are_listed_by_what_they_support()
    {
        _script.Wire.Models(
            GoogleWire.Model("model-pro", ["generateContent", "countTokens"], 1_048_576, 65_536, thinking: true),
            GoogleWire.Model("model-lite", ["generateContent"], 32_768, 8_192),
            GoogleWire.Model("model-embed", ["embedContent"], 2_048),
            GoogleWire.Model("model-counter", ["countTokens"]));

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Select(model => model.Name).Should().Equal("model-embed", "model-lite", "model-pro");
        listed.Single(model => model.Name == "model-pro").Should().Be(GoogleScript.ChatModel with { Name = "model-pro" });
        listed.Single(model => model.Name == "model-lite").Capabilities.HasFlag(ModelCapabilities.Reasoning).Should().BeFalse();
        var embed = listed.Single(model => model.Name == "model-embed");
        embed.Capabilities.Should().Be(ModelCapabilities.Embedding);
        embed.MaxOutputTokens.Should().BeNull();
    }

    [Fact]
    public async Task The_key__goes_in_its_header_and_never_in_the_address()
    {
        _script.Wire.Models(GoogleWire.Model("model-pro", ["generateContent"]));

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        check.Succeeded.Should().BeTrue();
        var request = _script.Wire.Received.Single();
        request.Headers["x-goog-api-key"].Should().Be(GoogleScript.Key);
        request.Query.Should().NotContain("key=");
    }

    [Fact]
    public async Task A_refused_key__fails_the_check()
    {
        _script.Server.Enqueue(GoogleWire.ModelsPath, new ScriptedHttpResponse(400, """{"error":{"code":400,"message":"API key not valid.","status":"INVALID_ARGUMENT"}}"""));
        _script.Server.Enqueue(GoogleWire.ModelsPath, new ScriptedHttpResponse(403, """{"error":{"code":403,"message":"Permission denied.","status":"PERMISSION_DENIED"}}"""));

        var invalid = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);
        var denied = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        invalid.Succeeded.Should().BeFalse();
        invalid.Message.Should().Contain("API key not valid.");
        denied.Message.Should().Contain("refused the credentials");
    }

    [Fact]
    public void The_retry_information__gives_the_delay()
    {
        GoogleProviderPlugin.RetryDelay("""{"error":{"details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"12.5s"}]}}""").Should().Be(TimeSpan.FromSeconds(12.5));
        GoogleProviderPlugin.RetryDelay("""{"error":{"details":[]}}""").Should().BeNull();
        GoogleProviderPlugin.RetryDelay("not json").Should().BeNull();
    }

    [Fact]
    public async Task An_unreachable_endpoint__is_a_transient_failure()
    {
        var instance = _script.Instance with { Endpoint = new Uri("http://127.0.0.1:1") };

        var listing = () => _script.Plugin.ListModelsAsync(instance, Cancellation);

        await listing.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public void The_known_embedding_models__have_their_widths()
    {
        _script.Plugin.Presets.Should().OnlyContain(model => model.Capabilities == ModelCapabilities.Embedding && model.EmbeddingDimensions > 0);
    }

    [Fact]
    public void The_plugin__registers_the_provider()
    {
        var builder = Substitute.For<IPluginBuilder>();

        new ModelsGooglePlugin().Register(builder);

        builder.Received(1).AddModelProvider<GoogleProviderPlugin>();
        new ModelsGooglePlugin().Manifest.Id.Should().Be(ModelsGooglePlugin.PluginId);
        _script.Plugin.Descriptor.Id.Should().Be("google");
    }
}

/// <summary>
/// One call per capability against the real Gemini API (the Live tier: run by hand or on a schedule, never in a merge).
/// They run only when <c>PRISM_RAG_LIVE_GOOGLE_API_KEY</c> holds a key.
/// </summary>
[Trait("Category", "Live")]
public sealed class GoogleLiveSmokeTests : IDisposable
{
    private const string KeyVariable = "PRISM_RAG_LIVE_GOOGLE_API_KEY";

    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private async Task<(GoogleProviderPlugin Plugin, ProviderInstance Instance, IReadOnlyList<ModelDescriptor> Models)> ConnectAsync()
    {
        var key = Environment.GetEnvironmentVariable(KeyVariable);
        Assert.SkipWhen(string.IsNullOrWhiteSpace(key), $"{KeyVariable} holds no key.");
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "live-google", key!, Cancellation);
        var plugin = new GoogleProviderPlugin(_secrets);
        var instance = new ProviderInstance { Id = "live", ProviderId = GoogleProviderPlugin.ProviderId, Credential = credential };
        return (plugin, instance, await plugin.ListModelsAsync(instance, Cancellation));
    }

    [Fact]
    public async Task A_chat_call__answers()
    {
        var (plugin, instance, models) = await ConnectAsync();
        using var client = plugin.CreateChatClient(instance, models.First(model => model.Capabilities.HasFlag(ModelCapabilities.Chat) && model.Name.Contains("flash", StringComparison.Ordinal)));

        var response = await client.GetResponseAsync("Answer with the single word: ready.", cancellationToken: Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task An_embedding_call__answers_with_the_declared_width()
    {
        var (plugin, instance, _) = await ConnectAsync();
        var model = plugin.Presets[0];
        using var generator = plugin.CreateEmbeddingGenerator(instance, model);

        var embeddings = await generator.GenerateAsync(["Prism-RAG live check."], cancellationToken: Cancellation);

        embeddings.Single().Vector.Length.Should().Be(model.EmbeddingDimensions);
    }

    [Fact]
    public async Task An_image__is_described()
    {
        var (plugin, instance, models) = await ConnectAsync();
        using var client = plugin.CreateChatClient(instance, models.First(model => model.Capabilities.HasFlag(ModelCapabilities.Vision) && model.Name.Contains("flash", StringComparison.Ordinal)));
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, [new TextContent("What colour is this pixel? One word."), new DataContent(png, "image/png")])], cancellationToken: Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
    }
}

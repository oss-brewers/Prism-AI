using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.Ollama.Tests;

/// <summary>The scripted Ollama server, the plugin, and an instance on the server.</summary>
public sealed class OllamaScript : IDisposable
{
    public OllamaScript(int timeoutSeconds = 30, bool withKey = false)
    {
        Wire = new OllamaWire(Server);
        Plugin = new OllamaProviderPlugin(Secrets);
        Instance = new ProviderInstance
        {
            Id = "ollama-scripted",
            ProviderId = OllamaProviderPlugin.ProviderId,
            Endpoint = Server.Address,
            Settings = new Dictionary<string, string> { ["timeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            Credential = withKey ? Secrets.StoreAsync(SecretScope.Platform, "ollama-key", "proxy-key", CancellationToken.None).GetAwaiter().GetResult() : null,
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public OllamaWire Wire { get; }

    public OllamaProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class OllamaChatFixture : ChatModelFixture
{
    private readonly OllamaScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => new("llama3.2", ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision);

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class OllamaEmbeddingFixture : EmbeddingModelFixture
{
    private readonly OllamaScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => new("nomic-embed-text", ModelCapabilities.Embedding, EmbeddingDimensions: 8);

    public override IEmbeddingWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class OllamaChatConformance(OllamaChatFixture fixture) : ChatModelConformanceTests<OllamaChatFixture>(fixture), IClassFixture<OllamaChatFixture>;

[Trait("Category", "Conformance")]
public sealed class OllamaEmbeddingConformance(OllamaEmbeddingFixture fixture) : EmbeddingModelConformanceTests<OllamaEmbeddingFixture>(fixture), IClassFixture<OllamaEmbeddingFixture>;

[Trait("Category", "Unit")]
public sealed class OllamaProviderPluginTests : IDisposable
{
    private readonly OllamaScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task The_local_models__are_listed_with_capabilities_and_sizes_from_the_server()
    {
        _script.Wire.Models(
            ("llama3.2:3b", ["completion", "tools"], 131072, null),
            ("llava", ["completion", "vision"], 4096, null),
            ("nomic-embed-text", ["embedding"], 8192, 768),
            ("mxbai-embed-large", [], null, null),
            ("phi3", [], null, null));

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Select(model => model.Name).Should().Equal("llama3.2:3b", "llava", "mxbai-embed-large", "nomic-embed-text", "phi3");
        var llama = listed.Single(model => model.Name == "llama3.2:3b");
        llama.Capabilities.Supports(ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput).Should().BeTrue();
        llama.ContextWindow.Should().Be(131072);
        listed.Single(model => model.Name == "llava").Capabilities.HasFlag(ModelCapabilities.Vision).Should().BeTrue();
        var embed = listed.Single(model => model.Name == "nomic-embed-text");
        embed.Capabilities.Should().Be(ModelCapabilities.Embedding);
        embed.EmbeddingDimensions.Should().Be(768);
        listed.Single(model => model.Name == "mxbai-embed-large").Capabilities.Should().Be(ModelCapabilities.Embedding, "the name says so when the server does not");
        listed.Single(model => model.Name == "phi3").Capabilities.Should().Be(ModelCapabilities.Chat | ModelCapabilities.Streaming);
    }

    [Fact]
    public async Task A_model_the_server_cannot_describe__is_still_listed()
    {
        _script.Server.Enqueue("/api/tags", new ScriptedHttpResponse(200, """{"models":[{"name":"broken","model":"broken","modified_at":"2026-11-27T00:00:00Z","size":1,"digest":"d"}]}"""));
        _script.Server.Enqueue("/api/show", new ScriptedHttpResponse(404, """{"error":"model not found"}"""));

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Should().ContainSingle().Which.Capabilities.Should().Be(ModelCapabilities.Chat | ModelCapabilities.Streaming);
    }

    [Fact]
    public async Task An_unreachable_server__is_a_clear_connection_error()
    {
        var instance = _script.Instance with { Endpoint = new Uri("http://127.0.0.1:1") };

        var check = await _script.Plugin.CheckConnectionAsync(instance, Cancellation);
        var listing = () => _script.Plugin.ListModelsAsync(instance, Cancellation);

        check.Succeeded.Should().BeFalse();
        check.Message.Should().Contain("http://127.0.0.1:1").And.Contain("could not be reached");
        await listing.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public async Task A_running_server__passes_the_check()
    {
        _script.Wire.Version();

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        check.Succeeded.Should().BeTrue();
        check.Latency.Should().NotBeNull();
    }

    [Fact]
    public async Task A_model_added_by_hand__answers_though_the_server_did_not_list_it()
    {
        _script.Wire.Models();
        _script.Wire.Text("Hello.", 3, 2);

        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);
        using var client = _script.Plugin.CreateChatClient(_script.Instance, new ModelDescriptor("my-finetune:latest", ModelCapabilities.Chat));
        var response = await client.GetResponseAsync("Hi.", cancellationToken: Cancellation);

        listed.Should().BeEmpty();
        response.Text.Should().Be("Hello.");
        _script.Wire.Received[^1].Body.Should().Contain("my-finetune:latest");
    }

    [Fact]
    public async Task A_key__is_sent_when_the_instance_has_one()
    {
        using var script = new OllamaScript(withKey: true);
        script.Wire.Version();

        await script.Plugin.CheckConnectionAsync(script.Instance, Cancellation);

        script.Wire.Received.Single().Headers["Authorization"].Should().Be("Bearer proxy-key");
        _script.Plugin.Descriptor.Id.Should().Be("ollama");
    }

    [Fact]
    public void The_plugin__registers_the_provider()
    {
        var builder = Substitute.For<IPluginBuilder>();

        new ModelsOllamaPlugin().Register(builder);

        builder.Received(1).AddModelProvider<OllamaProviderPlugin>();
        new ModelsOllamaPlugin().Manifest.Id.Should().Be(ModelsOllamaPlugin.PluginId);
    }

    [Fact]
    public void A_model_without_a_description__takes_its_kind_from_the_name()
    {
        OllamaProviderPlugin.Describe("all-minilm-embed", null).Capabilities.Should().Be(ModelCapabilities.Embedding);
        OllamaProviderPlugin.Describe("qwen2.5", null).Capabilities.Should().Be(ModelCapabilities.Chat | ModelCapabilities.Streaming);
    }
}

/// <summary>
/// A small model in an Ollama container answers a prompt and embeds a text. It is opt-in: it runs only when
/// <c>PRISM_RAG_OLLAMA_SMOKE_URL</c> names a server, such as one the nightly pipeline starts with a model pulled.
/// </summary>
[Trait("Category", "Integration")]
public sealed class OllamaContainerSmokeTests : IDisposable
{
    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private (OllamaProviderPlugin Plugin, ProviderInstance Instance) Connect()
    {
        var url = Environment.GetEnvironmentVariable("PRISM_RAG_OLLAMA_SMOKE_URL");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(url), "PRISM_RAG_OLLAMA_SMOKE_URL names no Ollama server.");
        return (new OllamaProviderPlugin(_secrets), new ProviderInstance { Id = "smoke", ProviderId = OllamaProviderPlugin.ProviderId, Endpoint = new Uri(url!) });
    }

    [Fact]
    public async Task A_small_model__answers_and_embeds()
    {
        var (plugin, instance) = Connect();
        var models = await plugin.ListModelsAsync(instance, Cancellation);
        var chat = models.First(model => model.Capabilities.HasFlag(ModelCapabilities.Chat));
        var embed = models.FirstOrDefault(model => model.Capabilities.HasFlag(ModelCapabilities.Embedding)) ?? chat;

        using var client = plugin.CreateChatClient(instance, chat);
        var answer = await client.GetResponseAsync("Answer with one word: ready.", cancellationToken: Cancellation);
        using var generator = plugin.CreateEmbeddingGenerator(instance, embed);
        var vectors = await generator.GenerateAsync(["Prism-RAG smoke check."], cancellationToken: Cancellation);

        answer.Text.Should().NotBeNullOrWhiteSpace();
        vectors.Single().Vector.Length.Should().BeGreaterThan(0);
    }
}

using System.Globalization;
using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.Bedrock.Tests;

/// <summary>The scripted Bedrock runtime, the plugin, and an instance on it with an access key in an in-memory secret store.</summary>
public sealed class BedrockScript : IDisposable
{
    /// <summary>The id of the instance's access key.</summary>
    public const string AccessKeyId = "TESTACCESSKEYID";

    /// <summary>The secret of the access key, built so that it does not look like a real one.</summary>
    public static readonly string Secret = "key-" + "bedrock-test-only";

    public BedrockScript(int timeoutSeconds = 30)
    {
        Wire = new BedrockWire(Server);
        Plugin = new BedrockProviderPlugin(Secrets);
        Instance = new ProviderInstance
        {
            Id = "bedrock-scripted",
            ProviderId = BedrockProviderPlugin.ProviderId,
            Endpoint = Server.Address,
            Region = "eu-west-1",
            Settings = new Dictionary<string, string>
            {
                ["timeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture),
                [BedrockProviderPlugin.AccessKeyIdSetting] = AccessKeyId,
            },
            Credential = Secrets.StoreAsync(SecretScope.Platform, "bedrock-key", Secret, CancellationToken.None).GetAwaiter().GetResult(),
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public BedrockWire Wire { get; }

    public BedrockProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    /// <summary>A chat model that sees images and reasons.</summary>
    public static ModelDescriptor ChatModel { get; } = new(
        "scripted-chat",
        ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision | ModelCapabilities.Reasoning,
        ContextWindow: 300_000,
        MaxOutputTokens: 10_000);

    /// <summary>An embedding model with widths to choose from.</summary>
    public static ModelDescriptor EmbeddingModel { get; } = new("scripted-embed", ModelCapabilities.Embedding, EmbeddingDimensions: 8, SelectableDimensions: [4, 8]);

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class BedrockChatFixture : ChatModelFixture
{
    private readonly BedrockScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => BedrockScript.ChatModel;

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class BedrockEmbeddingFixture : EmbeddingModelFixture
{
    private readonly BedrockScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => BedrockScript.EmbeddingModel;

    public override IEmbeddingWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class BedrockChatConformance(BedrockChatFixture fixture) : ChatModelConformanceTests<BedrockChatFixture>(fixture), IClassFixture<BedrockChatFixture>;

[Trait("Category", "Conformance")]
public sealed class BedrockEmbeddingConformance(BedrockEmbeddingFixture fixture) : EmbeddingModelConformanceTests<BedrockEmbeddingFixture>(fixture), IClassFixture<BedrockEmbeddingFixture>;

[Trait("Category", "Unit")]
public sealed class BedrockProviderPluginTests : IDisposable
{
    private readonly BedrockScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task Each_request__is_signed_with_the_access_key_for_the_instances_region()
    {
        _script.Wire.Text("Fine.", 3, 1);
        using var client = _script.Plugin.CreateChatClient(_script.Instance, BedrockScript.ChatModel);

        await client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        var authorization = _script.Wire.Received.Single().Headers["Authorization"];
        authorization.Should().StartWith("AWS4-HMAC-SHA256").And.Contain($"Credential={BedrockScript.AccessKeyId}/").And.Contain("/eu-west-1/bedrock/aws4_request");
    }

    [Fact]
    public async Task The_check__passes_when_the_runtime_takes_the_credentials()
    {
        _script.Server.Enqueue($"/model/{_script.Plugin.Presets[0].Name}/converse", new ScriptedHttpResponse(400, """{"message":"A conversation must start with a user message."}""") { Headers = new Dictionary<string, string> { ["x-amzn-ErrorType"] = "ValidationException" } });
        _script.Server.Enqueue($"/model/{_script.Plugin.Presets[0].Name}/converse", new ScriptedHttpResponse(403, """{"message":"The security token included in the request is invalid."}""") { Headers = new Dictionary<string, string> { ["x-amzn-ErrorType"] = "UnrecognizedClientException" } });

        var taken = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);
        var refused = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        taken.Succeeded.Should().BeTrue();
        refused.Succeeded.Should().BeFalse();
        refused.Message.Should().Contain("refused the credentials").And.Contain("security token");
    }

    [Fact]
    public async Task The_models__are_the_providers_own_with_their_widths()
    {
        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Should().BeEquivalentTo(_script.Plugin.Presets);
        listed.Where(model => model.Capabilities.HasFlag(ModelCapabilities.Embedding)).Should().OnlyContain(model => model.EmbeddingDimensions > 0);
        listed.Where(model => model.Capabilities.HasFlag(ModelCapabilities.Chat)).Should().OnlyContain(model => model.ContextWindow > 0);
        _script.Wire.Received.Should().BeEmpty();
    }

    [Fact]
    public async Task An_unreachable_endpoint__is_a_transient_failure()
    {
        using var client = _script.Plugin.CreateChatClient(_script.Instance with { Endpoint = new Uri("http://127.0.0.1:1") }, BedrockScript.ChatModel);

        var calling = () => client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        await calling.Should().ThrowAsync<TransientPortException>();
    }

    [Fact]
    public void The_plugin__registers_the_provider_with_its_regions()
    {
        var builder = Substitute.For<IPluginBuilder>();

        new ModelsBedrockPlugin().Register(builder);

        builder.Received(1).AddModelProvider<BedrockProviderPlugin>();
        new ModelsBedrockPlugin().Manifest.Id.Should().Be(ModelsBedrockPlugin.PluginId);
        _script.Plugin.Descriptor.Regions.Should().Contain(["us-east-1", "eu-west-1"]);
    }
}

/// <summary>
/// One call per capability against the real Bedrock runtime (the Live tier: run by hand or on a schedule, never in a
/// merge). They run only when <c>PRISM_RAG_LIVE_BEDROCK_ACCESS_KEY_ID</c> and <c>PRISM_RAG_LIVE_BEDROCK_SECRET</c> hold an
/// access key; <c>PRISM_RAG_LIVE_BEDROCK_REGION</c> names the region, us-east-1 otherwise.
/// </summary>
[Trait("Category", "Live")]
public sealed class BedrockLiveSmokeTests : IDisposable
{
    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private async Task<(BedrockProviderPlugin Plugin, ProviderInstance Instance)> ConnectAsync()
    {
        var id = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_BEDROCK_ACCESS_KEY_ID");
        var secret = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_BEDROCK_SECRET");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret), "PRISM_RAG_LIVE_BEDROCK_ACCESS_KEY_ID and PRISM_RAG_LIVE_BEDROCK_SECRET hold no access key.");
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "live-bedrock", secret!, Cancellation);
        var instance = new ProviderInstance
        {
            Id = "live",
            ProviderId = BedrockProviderPlugin.ProviderId,
            Region = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_BEDROCK_REGION") ?? BedrockProviderPlugin.DefaultRegion,
            Settings = new Dictionary<string, string> { [BedrockProviderPlugin.AccessKeyIdSetting] = id! },
            Credential = credential,
        };
        return (new BedrockProviderPlugin(_secrets), instance);
    }

    [Fact]
    public async Task A_chat_call__answers()
    {
        var (plugin, instance) = await ConnectAsync();
        using var client = plugin.CreateChatClient(instance, plugin.Presets.Single(model => model.Name == "amazon.nova-micro-v1:0"));

        var response = await client.GetResponseAsync("Answer with the single word: ready.", new ChatOptions { MaxOutputTokens = 16 }, Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.Usage!.OutputTokenCount.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task An_embedding_call__answers_with_the_declared_width()
    {
        var (plugin, instance) = await ConnectAsync();
        var model = plugin.Presets.Single(candidate => candidate.Capabilities.HasFlag(ModelCapabilities.Embedding));
        using var generator = plugin.CreateEmbeddingGenerator(instance, model);

        var embeddings = await generator.GenerateAsync(["Prism-RAG live check."], cancellationToken: Cancellation);

        embeddings.Single().Vector.Length.Should().Be(model.EmbeddingDimensions);
    }
}

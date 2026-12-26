using System.Globalization;
using Azure.Core;
using Microsoft.Extensions.AI;
using NSubstitute;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Plugins.Models.OpenAI.Tests;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.AzureOpenAI.Tests;

/// <summary>A managed identity that hands out a fixed token, and counts how often it was asked.</summary>
public sealed class FixedIdentity : TokenCredential, IAzureTokenCredentialSource
{
    /// <summary>The token it hands out, built so that it does not look like a real one.</summary>
    public static readonly string Token = "token-" + "azure-test-only";

    public int Requests { get; private set; }

    public string? ClientId { get; private set; }

    public TokenCredential For(string? managedIdentityClientId)
    {
        ClientId = managedIdentityClientId;
        return this;
    }

    public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
    {
        Requests++;
        requestContext.Scopes.Should().Equal(AzureOpenAIProviderPlugin.TokenScope);
        return new AccessToken(Token, TimeProvider.System.GetUtcNow().AddHours(1));
    }

    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
        ValueTask.FromResult(GetToken(requestContext, cancellationToken));
}

/// <summary>The scripted resource, the plugin, and an instance on it with its key in an in-memory secret store.</summary>
public sealed class AzureOpenAIScript : IDisposable
{
    /// <summary>The key the instance holds, built so that it does not look like a real one.</summary>
    public static readonly string Key = "key-" + "azure-test-only";

    public AzureOpenAIScript(int timeoutSeconds = 30, IReadOnlyDictionary<string, string>? settings = null)
    {
        Wire = new OpenAIWire(Server, "/openai/v1");
        Plugin = new AzureOpenAIProviderPlugin(new OpenAIConnection(Secrets), Identity);
        var all = new Dictionary<string, string>(settings ?? new Dictionary<string, string>()) { ["timeoutSeconds"] = timeoutSeconds.ToString(CultureInfo.InvariantCulture) };
        Instance = new ProviderInstance
        {
            Id = "azure-scripted",
            ProviderId = AzureOpenAIProviderPlugin.ProviderId,
            Endpoint = Server.Address,
            Settings = all,
            Credential = Secrets.StoreAsync(SecretScope.Platform, "azure-key", Key, CancellationToken.None).GetAwaiter().GetResult(),
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public FixedIdentity Identity { get; } = new();

    public OpenAIWire Wire { get; }

    public AzureOpenAIProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    /// <summary>A chat deployment, added by hand as the deployments are.</summary>
    public static ModelDescriptor ChatDeployment { get; } = new(
        "chat-deployment",
        ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision,
        ContextWindow: 128_000);

    /// <summary>An embedding deployment with widths to choose from.</summary>
    public static ModelDescriptor EmbeddingDeployment { get; } = new("embedding-deployment", ModelCapabilities.Embedding, ContextWindow: 8_191, EmbeddingDimensions: 8, SelectableDimensions: [4, 8]);

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class AzureOpenAIChatFixture : ChatModelFixture
{
    private readonly AzureOpenAIScript _script = new(timeoutSeconds: 10);

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => AzureOpenAIScript.ChatDeployment;

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class AzureOpenAIEmbeddingFixture : EmbeddingModelFixture
{
    private readonly AzureOpenAIScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => AzureOpenAIScript.EmbeddingDeployment;

    public override IEmbeddingWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class AzureOpenAIChatConformance(AzureOpenAIChatFixture fixture) : ChatModelConformanceTests<AzureOpenAIChatFixture>(fixture), IClassFixture<AzureOpenAIChatFixture>;

[Trait("Category", "Conformance")]
public sealed class AzureOpenAIEmbeddingConformance(AzureOpenAIEmbeddingFixture fixture) : EmbeddingModelConformanceTests<AzureOpenAIEmbeddingFixture>(fixture), IClassFixture<AzureOpenAIEmbeddingFixture>;

[Trait("Category", "Unit")]
public sealed class AzureOpenAIProviderPluginTests : IDisposable
{
    private readonly AzureOpenAIScript _script = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task A_deployment__is_called_by_its_name_with_the_key_in_the_api_key_header()
    {
        _script.Wire.Text("Fine.", 3, 1);
        using var client = _script.Plugin.CreateChatClient(_script.Instance, AzureOpenAIScript.ChatDeployment);

        await client.GetResponseAsync("Hello.", cancellationToken: Cancellation);

        var request = _script.Wire.Received.Single();
        request.Path.Should().Be("/openai/v1/chat/completions");
        request.Body.Should().Contain("\"model\":\"chat-deployment\"");
        request.Headers["api-key"].Should().Be(AzureOpenAIScript.Key);
        request.Headers.Should().NotContainKey("Authorization");
    }

    [Fact]
    public async Task A_managed_identity__signs_in_with_a_bearer_token_and_no_key()
    {
        using var script = new AzureOpenAIScript(settings: new Dictionary<string, string>
        {
            [AzureOpenAIProviderPlugin.AuthenticationSetting] = "managedIdentity",
            [AzureOpenAIProviderPlugin.ManagedIdentityClientIdSetting] = "identity-client-id",
        });
        script.Wire.Text("Fine.", 3, 1);
        script.Wire.Text("Again.", 3, 1);
        using var client = script.Plugin.CreateChatClient(script.Instance, AzureOpenAIScript.ChatDeployment);

        await client.GetResponseAsync("Hello.", cancellationToken: Cancellation);
        await client.GetResponseAsync("Hello again.", cancellationToken: Cancellation);

        script.Wire.Received.Should().OnlyContain(request => request.Headers["Authorization"] == "Bearer " + FixedIdentity.Token && !request.Headers.ContainsKey("api-key"));
        script.Identity.Requests.Should().Be(1, "a token is kept until shortly before it expires");
        script.Identity.ClientId.Should().Be("identity-client-id");
    }

    [Fact]
    public async Task The_check__lists_the_v1_models_and_needs_an_endpoint()
    {
        _script.Wire.ModelList("gpt-4o");

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);
        var without = await _script.Plugin.CheckConnectionAsync(_script.Instance with { Endpoint = null }, Cancellation);

        check.Succeeded.Should().BeTrue();
        _script.Wire.Received.Single().Path.Should().Be("/openai/v1/models");
        without.Succeeded.Should().BeFalse();
        without.Message.Should().Contain("endpoint");
    }

    [Fact]
    public async Task A_refused_key__fails_the_check()
    {
        _script.Wire.ModelListError(401);

        var check = await _script.Plugin.CheckConnectionAsync(_script.Instance, Cancellation);

        check.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task The_deployments__are_not_listed_but_added_by_hand()
    {
        var listed = await _script.Plugin.ListModelsAsync(_script.Instance, Cancellation);

        listed.Should().BeEmpty();
        _script.Wire.Received.Should().BeEmpty();
    }

    [Theory]
    [InlineData("https://my-resource.openai.azure.com", "https://my-resource.openai.azure.com/openai/v1")]
    [InlineData("https://my-resource.openai.azure.com/", "https://my-resource.openai.azure.com/openai/v1")]
    [InlineData("https://my-project.services.ai.azure.com/openai/v1/", "https://my-project.services.ai.azure.com/openai/v1")]
    public void The_api_address__is_the_resources_v1_api(string endpoint, string expected)
    {
        AzureOpenAIProviderPlugin.ApiAddress(new Uri(endpoint)).Should().Be(new Uri(expected));
    }

    [Fact]
    public async Task Speech__is_transcribed_and_synthesised_by_a_deployment()
    {
        _script.Wire.Raw("/audio/transcriptions", new ScriptedHttpResponse(200, """{"text":"Hello there.","language":"english","duration":1.5,"segments":[]}"""));
        _script.Wire.Raw("/audio/speech", new ScriptedHttpResponse(200, "ID3", "audio/mpeg"));
        var transcriber = _script.Plugin.CreateSpeechToText(_script.Instance, new ModelDescriptor("whisper-deployment", ModelCapabilities.SpeechToText));
        var speaker = _script.Plugin.CreateTextToSpeech(_script.Instance, new ModelDescriptor("tts-deployment", ModelCapabilities.TextToSpeech));
        using var audio = new MemoryStream([1, 2, 3]);

        var transcript = await transcriber.TranscribeAsync(audio, cancellationToken: Cancellation);
        var chunks = new List<AudioChunk>();
        await foreach (var chunk in speaker.SynthesizeAsync("Hello there.", cancellationToken: Cancellation))
        {
            chunks.Add(chunk);
        }

        transcript.Text.Should().Be("Hello there.");
        chunks.Should().ContainSingle().Which.MediaType.Should().Be("audio/mpeg");
        _script.Wire.Received.Select(request => request.Path).Should().Equal("/openai/v1/audio/transcriptions", "/openai/v1/audio/speech");
    }

    [Fact]
    public void The_plugin__registers_the_provider()
    {
        var builder = Substitute.For<IPluginBuilder>();
        builder.Services.Returns(new Microsoft.Extensions.DependencyInjection.ServiceCollection());

        new ModelsAzureOpenAIPlugin().Register(builder);

        builder.Received(1).AddModelProvider<AzureOpenAIProviderPlugin>();
        new ModelsAzureOpenAIPlugin().Manifest.Id.Should().Be(ModelsAzureOpenAIPlugin.PluginId);
        _script.Plugin.Descriptor.Id.Should().Be("azure-openai");
    }

    [Fact]
    public async Task An_instance_without_an_endpoint__cannot_make_a_client()
    {
        var making = () => _script.Plugin.CreateChatClient(_script.Instance with { Endpoint = null }, AzureOpenAIScript.ChatDeployment);

        making.Should().Throw<PermanentPortException>();
        await Task.CompletedTask;
    }
}

/// <summary>
/// One call per capability against a real resource (the Live tier: run by hand or on a schedule, never in a merge). They
/// run only when <c>PRISM_RAG_LIVE_AZURE_OPENAI_ENDPOINT</c> and <c>PRISM_RAG_LIVE_AZURE_OPENAI_API_KEY</c> are set, with
/// the deployments named in <c>PRISM_RAG_LIVE_AZURE_OPENAI_CHAT_DEPLOYMENT</c> and
/// <c>PRISM_RAG_LIVE_AZURE_OPENAI_EMBEDDING_DEPLOYMENT</c>.
/// </summary>
[Trait("Category", "Live")]
public sealed class AzureOpenAILiveSmokeTests : IDisposable
{
    private readonly InMemorySecretStore _secrets = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _secrets.Dispose();

    private async Task<(AzureOpenAIProviderPlugin Plugin, ProviderInstance Instance)> ConnectAsync(string deploymentVariable)
    {
        var endpoint = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_AZURE_OPENAI_ENDPOINT");
        var key = Environment.GetEnvironmentVariable("PRISM_RAG_LIVE_AZURE_OPENAI_API_KEY");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(deploymentVariable)), $"The Azure OpenAI resource, its key or {deploymentVariable} is not given.");
        var credential = await _secrets.StoreAsync(SecretScope.Platform, "live-azure", key!, Cancellation);
        return (new AzureOpenAIProviderPlugin(new OpenAIConnection(_secrets)), new ProviderInstance { Id = "live", ProviderId = AzureOpenAIProviderPlugin.ProviderId, Endpoint = new Uri(endpoint!), Credential = credential });
    }

    [Fact]
    public async Task A_chat_call__answers()
    {
        const string Variable = "PRISM_RAG_LIVE_AZURE_OPENAI_CHAT_DEPLOYMENT";
        var (plugin, instance) = await ConnectAsync(Variable);
        using var client = plugin.CreateChatClient(instance, new ModelDescriptor(Environment.GetEnvironmentVariable(Variable)!, ModelCapabilities.Chat));

        var response = await client.GetResponseAsync("Answer with the single word: ready.", new ChatOptions { MaxOutputTokens = 16 }, Cancellation);

        response.Text.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task An_embedding_call__answers()
    {
        const string Variable = "PRISM_RAG_LIVE_AZURE_OPENAI_EMBEDDING_DEPLOYMENT";
        var (plugin, instance) = await ConnectAsync(Variable);
        using var generator = plugin.CreateEmbeddingGenerator(instance, new ModelDescriptor(Environment.GetEnvironmentVariable(Variable)!, ModelCapabilities.Embedding));

        var embeddings = await generator.GenerateAsync(["Prism-RAG live check."], cancellationToken: Cancellation);

        embeddings.Single().Vector.Length.Should().BeGreaterThan(0);
    }
}

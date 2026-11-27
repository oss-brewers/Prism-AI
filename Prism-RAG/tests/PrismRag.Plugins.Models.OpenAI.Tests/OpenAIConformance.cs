using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;
using PrismRag.Conformance;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Testing.Plugins;

namespace PrismRag.Plugins.Models.OpenAI.Tests;

/// <summary>The scripted OpenAI endpoint, the plugin, and an instance on the endpoint with its key in an in-memory secret store.</summary>
public sealed class OpenAIScript : IDisposable
{
    /// <summary>The key the instance holds.</summary>
    public const string Key = "sk-openai-scripted"; // secret-scan:ignore — a fixture key

    public OpenAIScript(IReadOnlyDictionary<string, string>? settings = null)
    {
        Wire = new OpenAIWire(Server);
        Plugin = new OpenAIProviderPlugin(new OpenAIConnection(Secrets));
        var credential = Secrets.StoreAsync(SecretScope.Platform, "openai-key", Key, CancellationToken.None).GetAwaiter().GetResult();
        Instance = new ProviderInstance
        {
            Id = "openai-scripted",
            ProviderId = OpenAIProviderPlugin.ProviderId,
            Endpoint = new Uri(Server.Address, "/v1"),
            Settings = settings ?? new Dictionary<string, string> { [OpenAIConnection.TimeoutSetting] = "30" },
            Credential = credential,
        };
    }

    public ProviderHttpScript Server { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public OpenAIWire Wire { get; }

    public OpenAIProviderPlugin Plugin { get; }

    public ProviderInstance Instance { get; }

    public void Dispose()
    {
        Server.Dispose();
        Secrets.Dispose();
    }
}

public sealed class OpenAIChatFixture : ChatModelFixture
{
    // The kit's timeout case waits out the instance's timeout, so the kit's instance has a short one.
    private readonly OpenAIScript _script = new(new Dictionary<string, string> { [OpenAIConnection.TimeoutSetting] = "10" });

    public override IChatModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => _script.Plugin.Presets.Single(model => model.Name == "gpt-4o");

    public override IChatWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

public sealed class OpenAIEmbeddingFixture : EmbeddingModelFixture
{
    private readonly OpenAIScript _script = new();

    public override IEmbeddingModelFactory Factory => _script.Plugin;

    public override ProviderInstance Instance => _script.Instance;

    public override ModelDescriptor Model => _script.Plugin.Presets.Single(model => model.Name == "text-embedding-3-small");

    public override IEmbeddingWire Wire => _script.Wire;

    public override ValueTask DisposeAsync()
    {
        _script.Dispose();
        return base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class OpenAIChatConformance(OpenAIChatFixture fixture) : ChatModelConformanceTests<OpenAIChatFixture>(fixture), IClassFixture<OpenAIChatFixture>;

[Trait("Category", "Conformance")]
public sealed class OpenAIEmbeddingConformance(OpenAIEmbeddingFixture fixture) : EmbeddingModelConformanceTests<OpenAIEmbeddingFixture>(fixture), IClassFixture<OpenAIEmbeddingFixture>;

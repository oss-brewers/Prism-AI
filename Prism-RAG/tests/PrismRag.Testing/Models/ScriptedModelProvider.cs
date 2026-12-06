using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Security;

namespace PrismRag.Testing.Models;

/// <summary>
/// A model provider for tests, registered by the in-memory plugin as <c>scripted</c>. It accepts one API key, lists
/// two models and ships three presets, and its <c>mode</c> setting makes it behave like a provider without a listing
/// (<c>presets</c>), one whose listing fails (<c>failing</c>), one that never answers (<c>hang</c>), one whose chat echoes every prompt (<c>echo</c>), or one whose chat
/// fails every call (<c>down</c>). A refused key
/// is quoted back in the message, as careless providers do, so that a test can prove the platform masks it. Its
/// <c>requestsPerMinute</c> and <c>tokensPerMinute</c> settings give an instance rate limits, and its <c>balance</c>
/// setting the account balance it reports (FR-MOD-015).
/// </summary>
public sealed class ScriptedModelProvider(ISecretStore secrets) : IModelProviderPlugin, IModelPresets, IChatModelFactory, IEmbeddingModelFactory, IAccountBalanceProvider
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "scripted";

    /// <summary>The API key the provider accepts.</summary>
    public const string ValidKey = "scripted-valid-key-7f3a";

    /// <summary>The chat model it lists.</summary>
    public const string ChatModel = "scripted-chat";

    /// <summary>The embedding model it lists.</summary>
    public const string EmbeddingModel = "scripted-embed";

    /// <summary>A model only its presets know.</summary>
    public const string PresetOnlyModel = "scripted-legacy";

    private int _listings;

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "Scripted models (testing)",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "organisation": { "type": "string", "title": "Organisation" },
                "retries": { "type": "integer", "title": "Retries" },
                "mode": { "type": "string", "title": "Mode", "enum": ["listing", "presets", "failing", "hang", "echo", "down"] },
                "balance": { "type": "number", "title": "Balance" },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute" },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute" }
              }
            }
            """),
        Regions = ["eu", "us"],
    };

    /// <inheritdoc />
    public IReadOnlyList<ModelDescriptor> Presets { get; } =
    [
        new(ChatModel, ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools, ContextWindow: 8192, MaxOutputTokens: 1024),
        new(EmbeddingModel, ModelCapabilities.Embedding, ContextWindow: 512, EmbeddingDimensions: 64),
        new(PresetOnlyModel, ModelCapabilities.Chat, ContextWindow: 4096),
    ];

    /// <summary>How many times the provider was asked for its models, for tests of caching.</summary>
    public int Listings => Volatile.Read(ref _listings);

    /// <inheritdoc />
    public async Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (Mode(instance) == "hang")
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        }

        if (instance.Credential is not { } credential)
        {
            return ConnectionCheck.Failure("Enter an API key.");
        }

        var key = await secrets.RevealAsync(credential, cancellationToken).ConfigureAwait(false);
        return key == ValidKey ? ConnectionCheck.Success(TimeSpan.FromMilliseconds(12)) : ConnectionCheck.Failure($"The provider refused the key {key}.");
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        Interlocked.Increment(ref _listings);
        return Mode(instance) switch
        {
            "presets" => throw new NotSupportedException("The provider has no listing."),
            "failing" => throw new HttpRequestException("The provider's listing answered 503."),
            _ => Task.FromResult<IReadOnlyList<ModelDescriptor>>(
            [
                new(ChatModel, ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools),
                new(EmbeddingModel, ModelCapabilities.Embedding, EmbeddingDimensions: 64),
            ]),
        };
    }

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model) => Mode(instance) switch
    {
        // An instance in echo mode answers every prompt with itself; one that is down fails every call.
        "echo" => new ScriptedChatClient { EchoWhenUnscripted = true },
        "down" => new ScriptedChatClient { FailWhenUnscripted = () => new TransientPortException("The scripted provider is down.") },
        _ => new ScriptedChatClient(),
    };

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new HashEmbeddingGenerator(model.EmbeddingDimensions ?? HashEmbeddingGenerator.DefaultDimensions);
    }

    /// <summary>The balance the instance's <c>balance</c> setting holds, in dollars; none when it holds none.</summary>
    public Task<AccountBalance?> GetBalanceAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Task.FromResult(instance.Settings.TryGetValue("balance", out var text) && decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount)
            ? new AccountBalance(amount, "USD")
            : null);
    }

    private static string Mode(ProviderInstance instance) => instance.Settings.TryGetValue("mode", out var mode) ? mode : "listing";
}

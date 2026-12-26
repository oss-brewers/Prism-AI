using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Models.OpenAI;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsOpenAIPlugin))]

namespace PrismRag.Plugins.Models.OpenAI;

/// <summary>The OpenAI model provider, under the provider id <c>openai</c> (FR-MOD-001, FR-MOD-011).</summary>
public sealed class ModelsOpenAIPlugin() : PrismRagPluginBase(PluginId, "OpenAI models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.openai";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<OpenAIConnection>();
        builder.AddModelProvider<OpenAIProviderPlugin>();
    }
}

/// <summary>
/// The OpenAI provider: chat, embedding, speech-to-text and text-to-speech models, a listing from <c>/models</c> merged
/// with a catalogue of known models, and a connection check. Its clients go through the official SDK and the
/// <c>Microsoft.Extensions.AI</c> adapters, with the SDK's errors mapped to the port failures.
/// </summary>
public sealed class OpenAIProviderPlugin(OpenAIConnection connection) : IModelProviderPlugin, IModelPresets, IChatModelFactory, IEmbeddingModelFactory, ISpeechToTextModelFactory, ITextToSpeechModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "openai";

    /// <summary>Where the provider's API is, unless an instance says otherwise.</summary>
    public static readonly Uri DefaultEndpoint = new("https://api.openai.com/v1");

    private static readonly Lazy<IReadOnlyList<ModelDescriptor>> _presets = new(() =>
    {
        using var stream = typeof(OpenAIProviderPlugin).Assembly.GetManifestResourceStream("PrismRag.Plugins.Models.OpenAI.presets.json")
            ?? throw new InvalidOperationException("The catalogue of OpenAI models is missing from the plugin.");
        return OpenAIModels.ReadPresets(stream);
    });

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "OpenAI",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision
            | ModelCapabilities.Reasoning | ModelCapabilities.Embedding | ModelCapabilities.SpeechToText | ModelCapabilities.TextToSpeech,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "organisation": { "type": "string", "title": "Organisation", "description": "The organisation the requests are billed to, when the account has several." },
                "project": { "type": "string", "title": "Project", "description": "The project the requests belong to." },
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 100 unless set." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute", "description": "The account's request limit, which the platform keeps to." },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute", "description": "The account's token limit, which the platform keeps to." }
              }
            }
            """),
    };

    /// <inheritdoc />
    public IReadOnlyList<ModelDescriptor> Presets => _presets.Value;

    /// <inheritdoc />
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        OpenAIModels.CheckAsync(connection.Client(instance, DefaultEndpoint), cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        OpenAIModels.ListAsync(connection.Client(instance, DefaultEndpoint), OpenAIModels.FromName, cancellationToken);

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new ErrorMappingChatClient(connection.Client(instance, DefaultEndpoint).GetChatClient(model.Name).AsIChatClient());
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIEmbeddingGenerator(connection.Client(instance, DefaultEndpoint).GetEmbeddingClient(model.Name), model.Name, model.EmbeddingDimensions);
    }

    /// <inheritdoc />
    public ISpeechToText CreateSpeechToText(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAISpeechToText(connection.Client(instance, DefaultEndpoint).GetAudioClient(model.Name));
    }

    /// <inheritdoc />
    public ITextToSpeech CreateTextToSpeech(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAITextToSpeech(connection.Client(instance, DefaultEndpoint).GetAudioClient(model.Name));
    }
}

using System.ClientModel.Primitives;
using System.Net.Http.Headers;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenAI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Models.AzureOpenAI;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsAzureOpenAIPlugin))]

namespace PrismRag.Plugins.Models.AzureOpenAI;

/// <summary>The Azure OpenAI and Azure AI Foundry model provider, under the provider id <c>azure-openai</c> (FR-MOD-017).</summary>
public sealed class ModelsAzureOpenAIPlugin() : PrismRagPluginBase(PluginId, "Azure OpenAI models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.azure-openai";

    /// <inheritdoc />
    protected override string? License => "MIT";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<OpenAIConnection>();
        builder.Services.TryAddSingleton<IAzureTokenCredentialSource, ManagedIdentityCredentialSource>();
        builder.AddModelProvider<AzureOpenAIProviderPlugin>();
    }
}

/// <summary>Where an instance that signs in with a managed identity takes its token credential from.</summary>
public interface IAzureTokenCredentialSource
{
    /// <summary>The credential, for the user-assigned identity of the client id given, or the host's own identity when none is.</summary>
    TokenCredential For(string? managedIdentityClientId);
}

/// <summary>The host's managed identity, or the identity of its workload, through the Azure SDK's default chain.</summary>
internal sealed class ManagedIdentityCredentialSource : IAzureTokenCredentialSource
{
    public TokenCredential For(string? managedIdentityClientId) =>
        new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = managedIdentityClientId });
}

/// <summary>
/// An Azure OpenAI or Azure AI Foundry resource: its deployments are its models, for chat, embedding and speech,
/// through the OpenAI SDK on the resource's v1 API (<c>{endpoint}/openai/v1</c>), with the SDK's errors mapped as for
/// OpenAI. A deployment's name is the model's name; the deployments are added to an instance by hand, as the data
/// plane does not list them. An instance signs in with the resource's key (in the <c>api-key</c> header) or with a
/// managed identity (a bearer token for Cognitive Services).
/// </summary>
public sealed class AzureOpenAIProviderPlugin(OpenAIConnection connection, IAzureTokenCredentialSource? identities = null)
    : IModelProviderPlugin, IChatModelFactory, IEmbeddingModelFactory, ISpeechToTextModelFactory, ITextToSpeechModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "azure-openai";

    /// <summary>The setting that says how an instance signs in: <c>key</c> (the default) or <c>managedIdentity</c>.</summary>
    public const string AuthenticationSetting = "authentication";

    /// <summary>The setting of the client id of a user-assigned managed identity.</summary>
    public const string ManagedIdentityClientIdSetting = "managedIdentityClientId";

    /// <summary>The scope of the token a managed identity asks for.</summary>
    public const string TokenScope = "https://cognitiveservices.azure.com/.default";

    private const string ApiPath = "openai/v1";

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "Azure OpenAI",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision
            | ModelCapabilities.Reasoning | ModelCapabilities.Embedding | ModelCapabilities.SpeechToText | ModelCapabilities.TextToSpeech,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "authentication": { "type": "string", "enum": ["key", "managedIdentity"], "title": "Sign in with", "description": "The resource's key, or the host's managed identity. The key unless set." },
                "managedIdentityClientId": { "type": "string", "title": "Managed identity client id", "description": "The client id of a user-assigned identity; the host's own identity when not set." },
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 100 unless set." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute", "description": "The deployment's request limit, which the platform keeps to." },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute", "description": "The deployment's token limit, which the platform keeps to." }
              }
            }
            """),
    };

    /// <summary>Checks the resource with the listing of its v1 API's models, which needs a credential it takes.</summary>
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Endpoint is null
            ? Task.FromResult(ConnectionCheck.Failure("An Azure OpenAI instance needs the endpoint of its resource, such as https://my-resource.openai.azure.com."))
            : OpenAIModels.CheckAsync(Client(instance), cancellationToken);
    }

    /// <summary>The data plane does not list a resource's deployments: they are added to the instance by hand.</summary>
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ModelDescriptor>>([]);

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new ErrorMappingChatClient(Client(instance).GetChatClient(model.Name).AsIChatClient());
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIEmbeddingGenerator(Client(instance).GetEmbeddingClient(model.Name), model.Name, model.EmbeddingDimensions);
    }

    /// <inheritdoc />
    public ISpeechToText CreateSpeechToText(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAISpeechToText(Client(instance).GetAudioClient(model.Name));
    }

    /// <inheritdoc />
    public ITextToSpeech CreateTextToSpeech(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAITextToSpeech(Client(instance).GetAudioClient(model.Name));
    }

    /// <summary>The address of the resource's v1 API: the endpoint given, with <c>/openai/v1</c> when it does not end so.</summary>
    public static Uri ApiAddress(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var text = endpoint.ToString().TrimEnd('/');
        return new Uri(text.EndsWith("/" + ApiPath, StringComparison.OrdinalIgnoreCase) ? text : $"{text}/{ApiPath}");
    }

    private OpenAIClient Client(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var endpoint = instance.Endpoint ?? throw new PermanentPortException("An Azure OpenAI instance needs the endpoint of its resource.");
        PipelinePolicy authentication = instance.Settings.TryGetValue(AuthenticationSetting, out var mode) && mode == "managedIdentity"
            ? new TokenPolicy((identities ?? new ManagedIdentityCredentialSource()).For(instance.Settings.TryGetValue(ManagedIdentityClientIdSetting, out var clientId) && !string.IsNullOrWhiteSpace(clientId) ? clientId : null))
            : connection.KeyPolicy(instance.Credential, "api-key");
        return connection.Client(instance with { Endpoint = ApiAddress(endpoint) }, ApiAddress(endpoint), authentication: authentication);
    }

    /// <summary>Puts a bearer token of the managed identity on each request, asking for a new one shortly before it expires.</summary>
    private sealed class TokenPolicy(TokenCredential credential) : PipelinePolicy
    {
        private static readonly TokenRequestContext _context = new([TokenScope]);
        private AccessToken? _token;

        public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex) =>
            ProcessAsync(message, pipeline, currentIndex).AsTask().GetAwaiter().GetResult();

        public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
        {
            ArgumentNullException.ThrowIfNull(message);
            var token = await TokenAsync(message.CancellationToken).ConfigureAwait(false);
            message.Request.Headers.Remove("api-key");
            message.Request.Headers.Set("Authorization", new AuthenticationHeaderValue("Bearer", token).ToString());
            await ProcessNextAsync(message, pipeline, currentIndex).ConfigureAwait(false);
        }

        private async Task<string> TokenAsync(CancellationToken cancellationToken)
        {
            // Requests that find the token old at once each ask for one; the credential caches, so that costs little.
            if (_token is { } current && current.ExpiresOn > TimeProvider.System.GetUtcNow().AddMinutes(5))
            {
                return current.Token;
            }

            try
            {
                var token = await credential.GetTokenAsync(_context, cancellationToken).ConfigureAwait(false);
                _token = token;
                return token.Token;
            }
            catch (AuthenticationFailedException exception)
            {
                throw new AuthenticationPortException("The managed identity could not get a token for Azure OpenAI.", exception);
            }
        }
    }
}

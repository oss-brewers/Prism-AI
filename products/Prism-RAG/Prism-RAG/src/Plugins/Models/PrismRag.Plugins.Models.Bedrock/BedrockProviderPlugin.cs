using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.Bedrock;
using PrismRag.Plugins.Models.Shared;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsBedrockPlugin))]

namespace PrismRag.Plugins.Models.Bedrock;

/// <summary>The Amazon Bedrock model provider, under the provider id <c>bedrock</c> (FR-MOD-017).</summary>
public sealed class ModelsBedrockPlugin() : PrismRagPluginBase(PluginId, "Amazon Bedrock models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.bedrock";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddModelProvider<BedrockProviderPlugin>();
    }
}

/// <summary>
/// Amazon Bedrock: chat models through the Converse API and embedding models, by the provider's
/// <c>Microsoft.Extensions.AI</c> integration on the Bedrock runtime client. An instance is in a region; it signs with
/// an access key (its id a setting, its secret the instance's credential, read from the secret store on the first
/// request) or, without a credential, with the host's own AWS credentials (an instance role, a workload identity).
/// The runtime has no listing: the plugin offers the provider's own models it knows, and the others a workspace may
/// use (or their inference profiles) are added by hand.
/// </summary>
public sealed class BedrockProviderPlugin(ISecretStore secrets, IProviderHttpClientFactory? httpClients = null) : IModelProviderPlugin, IModelPresets, IChatModelFactory, IEmbeddingModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "bedrock";

    /// <summary>The setting of the access key's id, whose secret is the instance's credential.</summary>
    public const string AccessKeyIdSetting = "accessKeyId";

    /// <summary>The region of an instance that names none.</summary>
    public const string DefaultRegion = "us-east-1";

    private const string Name = "Amazon Bedrock";

    private const ModelCapabilities ChatCapabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput;

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = Name,
        Capabilities = ChatCapabilities | ModelCapabilities.Vision | ModelCapabilities.Reasoning | ModelCapabilities.Embedding,
        Regions = ["us-east-1", "us-east-2", "us-west-2", "ca-central-1", "sa-east-1", "eu-central-1", "eu-west-1", "eu-west-2", "eu-west-3", "eu-north-1", "ap-south-1", "ap-northeast-1", "ap-northeast-2", "ap-southeast-1", "ap-southeast-2"],
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "accessKeyId": { "type": "string", "title": "Access key id", "description": "The id of the access key whose secret is the instance's key. Without a key, the host's own AWS credentials sign the requests." },
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 100 unless set." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute", "description": "The account's request limit, which the platform keeps to." },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute", "description": "The account's token limit, which the platform keeps to." }
              }
            }
            """),
    };

    /// <summary>The provider's own models, which every account in a region with them can call on demand.</summary>
    public IReadOnlyList<ModelDescriptor> Presets { get; } =
    [
        new("amazon.nova-premier-v1:0", ChatCapabilities | ModelCapabilities.Vision, ContextWindow: 1_000_000, MaxOutputTokens: 32_000),
        new("amazon.nova-pro-v1:0", ChatCapabilities | ModelCapabilities.Vision, ContextWindow: 300_000, MaxOutputTokens: 10_000),
        new("amazon.nova-lite-v1:0", ChatCapabilities | ModelCapabilities.Vision, ContextWindow: 300_000, MaxOutputTokens: 10_000),
        new("amazon.nova-micro-v1:0", ChatCapabilities, ContextWindow: 128_000, MaxOutputTokens: 10_000),
        new("amazon.titan-embed-text-v2:0", ModelCapabilities.Embedding, ContextWindow: 8_192, EmbeddingDimensions: 1024, SelectableDimensions: [256, 512, 1024]),
    ];

    /// <summary>
    /// Checks the instance's credentials and region with a request the runtime refuses as invalid, which costs nothing: a
    /// refused request passes, as the credentials were taken; refused credentials or an unreachable region fail.
    /// </summary>
    public async Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var (client, owned) = Client(instance);
        using var _ = owned;
        return await ProviderChecks.CheckAsync(
            async token =>
            {
                try
                {
                    await client.ConverseAsync(new ConverseRequest { ModelId = Presets[0].Name, Messages = [] }, token).ConfigureAwait(false);
                }
                catch (Exception exception) when (Map(exception, token) is PermanentPortException and not AuthenticationPortException)
                {
                    // The runtime read the request and refused it: the credentials and the region are good.
                }
            },
            Map,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The runtime has no listing: the instance's models are the presets and those added by hand.</summary>
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken) =>
        Task.FromResult(Presets);

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var (client, owned) = Client(instance);
        return new ProviderErrorChatClient(client.AsIChatClient(model.Name), Map, owned);
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var (client, owned) = Client(instance);
        return new ProviderErrorEmbeddingGenerator(client.AsIEmbeddingGenerator(model.Name, model.EmbeddingDimensions), Map, owned);
    }

    /// <summary>The failure an exception of the SDK or of HTTP becomes, or null when it stays as it is.</summary>
    public static Exception? Map(Exception exception, CancellationToken cancellationToken) =>
        ProviderErrors.Map(Name, exception, cancellationToken, static thrown => thrown switch
        {
            // A stream whose frames cannot be read (a checksum that fails, a frame cut short) cannot be trusted.
            _ when IsEventStreamFailure(thrown) => new PermanentPortException($"{Name}'s answer could not be read.", thrown),
            AmazonServiceException service when (int)service.StatusCode > 0 => ProviderErrors.FromStatus(Name, (int)service.StatusCode, null, service.Message),
            AmazonServiceException service => new TransientPortException($"{Name} failed. {service.Message}", service),
            _ => null,
        });

    private static bool IsEventStreamFailure(Exception exception)
    {
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner.GetType().Name.Contains("EventStream", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private (AmazonBedrockRuntimeClient Client, IDisposable Owned) Client(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        // The SDK signs each request before it reaches the HTTP client, so the handler adds nothing to it.
        var handler = new ProviderHttpHandler(Name, secrets, credential: null, authenticate: null);
        var http = ProviderHttp.Client(instance, httpClients, handler);
        var region = instance.Region ?? DefaultRegion;
        var config = new AmazonBedrockRuntimeConfig
        {
            MaxErrorRetry = 0,
            Timeout = ProviderHttp.TimeoutOf(instance),
            HttpClientFactory = new FixedHttpClientFactory(http),
        };
        if (instance.Endpoint is { } endpoint)
        {
            config.ServiceURL = endpoint.ToString();
            config.AuthenticationRegion = region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
        }

        var client = instance.Credential is { } reference
            ? new AmazonBedrockRuntimeClient(new SecretStoreCredentials(secrets, reference, ProviderHttp.Setting(instance, AccessKeyIdSetting) ?? string.Empty), config)
            : new AmazonBedrockRuntimeClient(config);
        return (client, new OwnedResources(client, http));
    }

    /// <summary>Gives the SDK the instance's HTTP client, which the plugin owns.</summary>
    private sealed class FixedHttpClientFactory(HttpClient client) : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig) => client;

        public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => false;

        public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;
    }

    /// <summary>An access key whose secret is read from the secret store once, when the first request is signed.</summary>
    private sealed class SecretStoreCredentials(ISecretStore secrets, SecretRef reference, string accessKeyId) : AWSCredentials
    {
        private Task<string>? _secret;

        public override ImmutableCredentials GetCredentials() => GetCredentialsAsync().GetAwaiter().GetResult();

        public override async Task<ImmutableCredentials> GetCredentialsAsync()
        {
            var reveal = Volatile.Read(ref _secret) ?? Interlocked.CompareExchange(ref _secret, secrets.RevealAsync(reference, CancellationToken.None), null) ?? _secret!;
            try
            {
                return new ImmutableCredentials(accessKeyId, await reveal.ConfigureAwait(false), token: null);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _ = Interlocked.CompareExchange(ref _secret, null, reveal);
                throw new PermanentPortException("The credential of the provider instance could not be read from the secret store.", exception);
            }
        }
    }
}

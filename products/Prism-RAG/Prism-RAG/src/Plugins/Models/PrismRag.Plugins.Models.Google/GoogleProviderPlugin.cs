using System.Globalization;
using System.Text.Json;
using System.Web;
using Google.GenAI;
using Google.GenAI.Types;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.Google;
using PrismRag.Plugins.Models.Shared;
using PrismRag.Plugins.Sdk;
using GoogleClient = Google.GenAI.Client;
using GoogleClientOptions = Google.GenAI.Types.ClientOptions;
using GoogleModel = Google.GenAI.Types.Model;

[assembly: PrismRagPlugin(typeof(ModelsGooglePlugin))]

namespace PrismRag.Plugins.Models.Google;

/// <summary>The Google Gemini model provider, under the provider id <c>google</c> (FR-MOD-017).</summary>
public sealed class ModelsGooglePlugin() : PrismRagPluginBase(PluginId, "Google Gemini models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.google";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddModelProvider<GoogleProviderPlugin>();
    }
}

/// <summary>
/// The Gemini API: chat models that see images, and embedding models, through the provider's SDK and its
/// <c>Microsoft.Extensions.AI</c> adapters. The models and what each can do come from the provider's listing, with the
/// widths of the known embedding models from a small catalogue; the key goes in the <c>x-goog-api-key</c> header of each
/// request, read from the secret store on the first; a rate limit's delay is read from the error's retry information.
/// </summary>
public sealed class GoogleProviderPlugin(ISecretStore secrets, IProviderHttpClientFactory? httpClients = null) : IModelProviderPlugin, IModelPresets, IChatModelFactory, IEmbeddingModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "google";

    /// <summary>Where the Gemini API is, unless an instance says otherwise.</summary>
    public static readonly Uri DefaultEndpoint = new("https://generativelanguage.googleapis.com/");

    private const string Name = "Google Gemini";

    // The SDK needs a key to make a client; the handler puts the instance's real key on each request in its place.
    private const string PlaceholderKey = "set-per-request";

    private const ModelCapabilities ChatCapabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision;

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = Name,
        Capabilities = ChatCapabilities | ModelCapabilities.Reasoning | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 100 unless set." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute", "description": "The account's request limit, which the platform keeps to." },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute", "description": "The account's token limit, which the platform keeps to." }
              }
            }
            """),
    };

    /// <summary>The embedding models whose widths the listing does not give.</summary>
    public IReadOnlyList<ModelDescriptor> Presets { get; } =
    [
        new("gemini-embedding-001", ModelCapabilities.Embedding, ContextWindow: 2048, EmbeddingDimensions: 3072, SelectableDimensions: [768, 1536, 3072]),
        new("text-embedding-004", ModelCapabilities.Embedding, ContextWindow: 2048, EmbeddingDimensions: 768),
    ];

    /// <inheritdoc />
    public async Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var (client, owned) = Client(instance);
        using var _ = owned;
        return await ProviderChecks.CheckAsync(
            async token =>
            {
                await foreach (var model in (await client.Models.ListAsync(new ListModelsConfig { PageSize = 1 }, token).ConfigureAwait(false)).WithCancellation(token).ConfigureAwait(false))
                {
                    break;
                }
            },
            Map,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var (client, owned) = Client(instance);
        using var _ = owned;
        try
        {
            var models = new List<ModelDescriptor>();
            await foreach (var model in (await client.Models.ListAsync(new ListModelsConfig { PageSize = 100 }, cancellationToken).ConfigureAwait(false)).WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                if (Describe(model) is { } described)
                {
                    models.Add(described);
                }
            }

            return [.. models.OrderBy(model => model.Name, StringComparer.Ordinal)];
        }
        catch (Exception exception) when (Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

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

    /// <summary>
    /// What a listed model can do, from the methods it supports: a model that generates content chats, sees images,
    /// calls tools and answers to a schema, and reasons when it thinks; one that embeds is an embedding model. A model
    /// that does neither, such as one that only counts tokens, is left out.
    /// </summary>
    public static ModelDescriptor? Describe(GoogleModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var name = model.Name ?? string.Empty;
        name = name.StartsWith("models/", StringComparison.Ordinal) ? name["models/".Length..] : name;
        var actions = model.SupportedActions ?? [];
        var capabilities = ModelCapabilities.None;
        if (actions.Contains("generateContent"))
        {
            capabilities |= ChatCapabilities | (model.Thinking == true ? ModelCapabilities.Reasoning : ModelCapabilities.None);
        }

        if (actions.Contains("embedContent") || actions.Contains("batchEmbedContents"))
        {
            capabilities |= ModelCapabilities.Embedding;
        }

        return name.Length == 0 || capabilities == ModelCapabilities.None
            ? null
            : new ModelDescriptor(name, capabilities, ContextWindow: model.InputTokenLimit, MaxOutputTokens: capabilities.HasFlag(ModelCapabilities.Chat) ? model.OutputTokenLimit : null);
    }

    /// <summary>The failure an exception of the SDK or of HTTP becomes, or null when it stays as it is.</summary>
    public static Exception? Map(Exception exception, CancellationToken cancellationToken) =>
        ProviderErrors.Map(Name, exception, cancellationToken, static thrown => thrown switch
        {
            ClientError client => ProviderErrors.FromStatus(Name, StatusOf(client, 400), null, client.Message),
            ServerError server => ProviderErrors.FromStatus(Name, StatusOf(server, 500), null, server.Message),
            ApiException api => new PermanentPortException($"{Name} refused the request. {api.Message}", api),
            _ => null,
        });

    /// <summary>The delay a rate-limit error asks for in its retry information (<c>google.rpc.RetryInfo</c>), such as <c>"7s"</c>.</summary>
    public static TimeSpan? RetryDelay(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var detail in details.EnumerateArray())
                {
                    if (detail.TryGetProperty("retryDelay", out var delay) && delay.GetString() is { Length: > 1 } text && text.EndsWith('s', StringComparison.Ordinal)
                        && double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
                    {
                        return TimeSpan.FromSeconds(seconds);
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static int StatusOf(ApiException exception, int fallback) =>
        exception.StatusCode is > 0 and var code ? code : fallback;

    // The key goes in its header; the SDK may also have put the placeholder in the query.
    private static void Authenticate(HttpRequestMessage request, string key)
    {
        ProviderHttpHandler.Header("x-goog-api-key")(request, key);
        if (request.RequestUri is { Query.Length: > 1 } uri)
        {
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (query["key"] is not null)
            {
                query.Remove("key");
                request.RequestUri = new UriBuilder(uri) { Query = query.ToString() }.Uri;
            }
        }
    }

    private (GoogleClient Client, IDisposable Owned) Client(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var handler = new ProviderHttpHandler(Name, secrets, instance.Credential, Authenticate, RetryDelay);
        var http = ProviderHttp.Client(instance, httpClients, handler);
        var client = new GoogleClient(
            enterprise: false,
            vertexAI: false,
            apiKey: PlaceholderKey,
            httpOptions: new HttpOptions
            {
                BaseUrl = (instance.Endpoint ?? DefaultEndpoint).ToString().TrimEnd('/'),
                Timeout = (int)ProviderHttp.TimeoutOf(instance).TotalMilliseconds,
                RetryOptions = new HttpRetryOptions { Attempts = 1 },
            },
            clientOptions: new GoogleClientOptions { HttpClientFactory = () => http });
        return (client, new OwnedResources(client as IDisposable, http));
    }
}

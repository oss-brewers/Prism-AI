using Anthropic;
using Anthropic.Core;
using Anthropic.Exceptions;
using Anthropic.Models.Models;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Security;
using PrismRag.Plugins.Models.Anthropic;
using PrismRag.Plugins.Models.Shared;
using PrismRag.Plugins.Sdk;
using ModelCapabilities = PrismRag.Abstractions.Models.ModelCapabilities;

[assembly: PrismRagPlugin(typeof(ModelsAnthropicPlugin))]

namespace PrismRag.Plugins.Models.Anthropic;

/// <summary>The Anthropic model provider, under the provider id <c>anthropic</c> (FR-MOD-017).</summary>
public sealed class ModelsAnthropicPlugin() : PrismRagPluginBase(PluginId, "Anthropic models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.anthropic";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddModelProvider<AnthropicProviderPlugin>();
    }
}

/// <summary>
/// The Anthropic provider: chat models with tools, vision and reasoning content, through the provider's SDK and its
/// <c>Microsoft.Extensions.AI</c> chat client (the client the Agent Framework's Anthropic bridge wraps). Its models and
/// what each can do come from the provider's listing; the key goes in the <c>x-api-key</c> header of each request, read
/// from the secret store on the first; the SDK's errors are mapped to the port failures.
/// </summary>
public sealed class AnthropicProviderPlugin(ISecretStore secrets, IProviderHttpClientFactory? httpClients = null) : IModelProviderPlugin, IChatModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "anthropic";

    /// <summary>The setting that says how a model is asked to reason: <c>adaptive</c> (current models) or <c>extended</c> (older ones).</summary>
    public const string ThinkingSetting = "thinking";

    /// <summary>Where the provider's API is, unless an instance says otherwise.</summary>
    public static readonly Uri DefaultEndpoint = new("https://api.anthropic.com");

    private const string Name = "Anthropic";

    // The SDK needs a key to make a client; the handler puts the instance's real key on each request in its place.
    private const string PlaceholderKey = "set-per-request";

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = Name,
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Vision | ModelCapabilities.Reasoning,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "thinking": { "type": "string", "enum": ["adaptive", "extended"], "title": "Reasoning", "description": "How a model is asked to reason: adaptive for current models, extended for older ones. Adaptive unless set." },
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)", "description": "How long a request may take; 100 unless set." },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute", "description": "The account's request limit, which the platform keeps to." },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute", "description": "The account's token limit, which the platform keeps to." }
              }
            }
            """),
    };

    /// <inheritdoc />
    public async Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var (client, owned) = Client(instance);
        using var _ = owned;
        return await ProviderChecks.CheckAsync(token => client.Models.List(new ModelListParams { Limit = 1 }, token), Map, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var (client, owned) = Client(instance);
        using var _ = owned;
        try
        {
            var models = new List<ModelDescriptor>();
            var page = await client.Models.List(new ModelListParams { Limit = 100 }, cancellationToken).ConfigureAwait(false);
            while (true)
            {
                models.AddRange(page.Items.Select(Describe));
                if (!page.HasNext())
                {
                    break;
                }

                page = await page.Next(cancellationToken).ConfigureAwait(false);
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
        var thinking = ProviderHttp.Setting(instance, ThinkingSetting) == "extended" ? AnthropicThinkingMode.Extended : AnthropicThinkingMode.Adaptive;
        return new ProviderErrorChatClient(client.AsIChatClient(model.Name, model.MaxOutputTokens, thinking), Map, owned);
    }

    /// <summary>
    /// What a listed model can do: every model chats, streams and calls tools; it sees images, answers to a schema and
    /// reasons when the listing says so, or, from a listing that says nothing of it, is taken to.
    /// </summary>
    public static ModelDescriptor Describe(ModelInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools;
        var declared = Read(() => model.Capabilities);
        capabilities |= Read(() => declared?.ImageInput.Supported) ?? true ? ModelCapabilities.Vision : ModelCapabilities.None;
        capabilities |= Read(() => declared?.StructuredOutputs.Supported) ?? true ? ModelCapabilities.StructuredOutput : ModelCapabilities.None;
        capabilities |= Read(() => declared?.Thinking.Supported) ?? true ? ModelCapabilities.Reasoning : ModelCapabilities.None;
        return new ModelDescriptor(model.ID, capabilities, ContextWindow: Tokens(Read(() => model.MaxInputTokens)), MaxOutputTokens: Tokens(Read(() => model.MaxTokens)));
    }

    /// <summary>The failure an exception of the SDK or of HTTP becomes, or null when it stays as it is.</summary>
    public static Exception? Map(Exception exception, CancellationToken cancellationToken) =>
        ProviderErrors.Map(Name, exception, cancellationToken, static thrown => thrown switch
        {
            AnthropicApiException api => ProviderErrors.FromStatus(Name, (int)api.StatusCode, null, api.Message),
            AnthropicSseException sse => sse.Type?.ToString() switch
            {
                { } type when type.Contains("overloaded", StringComparison.OrdinalIgnoreCase) || type.Contains("api_error", StringComparison.OrdinalIgnoreCase) =>
                    new TransientPortException($"{Name} failed while it answered.", sse),
                { } type when type.Contains("rate_limit", StringComparison.OrdinalIgnoreCase) => new ThrottledPortException($"{Name} is limiting requests.", TimeSpan.FromSeconds(1), sse),
                _ => new PermanentPortException($"{Name}'s answer could not be read.", sse),
            },
            AnthropicInvalidDataException invalid => new PermanentPortException($"{Name}'s answer could not be read.", invalid),
            AnthropicIOException io => new TransientPortException($"{Name} could not be reached.", io),
            _ => null,
        });

    private static int? Tokens(long? count) => count is > 0 ? (int)Math.Min(count.Value, int.MaxValue) : null;

    // A field the listing leaves out throws when it is read; it is taken as not said.
    private static T? Read<T>(Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is AnthropicException or InvalidOperationException or KeyNotFoundException or System.Text.Json.JsonException)
        {
            return default;
        }
    }

    private (AnthropicClient Client, IDisposable Owned) Client(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var handler = new ProviderHttpHandler(Name, secrets, instance.Credential, ProviderHttpHandler.Header("x-api-key"));
        var http = ProviderHttp.Client(instance, httpClients, handler);
        var client = new AnthropicClient(new ClientOptions
        {
            HttpClient = http,
            BaseUrl = (instance.Endpoint ?? DefaultEndpoint).ToString().TrimEnd('/'),
            MaxRetries = 0,
            Timeout = ProviderHttp.TimeoutOf(instance),
            ApiKey = PlaceholderKey,
        });
        return (client, new OwnedResources(client, http));
    }
}

using System.ClientModel;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Models.OpenAI.Common;
using PrismRag.Plugins.Models.OpenAICompatible;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ModelsOpenAICompatiblePlugin))]

namespace PrismRag.Plugins.Models.OpenAICompatible;

/// <summary>The provider of any endpoint that speaks the OpenAI API, under the provider id <c>openai-compatible</c> (FR-MOD-017).</summary>
public sealed class ModelsOpenAICompatiblePlugin() : PrismRagPluginBase(PluginId, "OpenAI-compatible models", PortId.ModelProvider)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "models.openai-compatible";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<OpenAIConnection>();
        builder.AddModelProvider<OpenAICompatibleProviderPlugin>();
    }
}

/// <summary>What an instance of a compatible endpoint can and cannot do, from its settings.</summary>
/// <param name="SupportsTools">The endpoint's models can call tools (<c>supportsTools</c>, on by default).</param>
/// <param name="SupportsJsonSchema">The endpoint holds answers to a JSON schema (<c>supportsJsonSchema</c>, on by default).</param>
/// <param name="StreamUsage">The endpoint reports usage at the end of a stream (<c>streamUsage</c>, on by default).</param>
/// <param name="ReasoningTag">The tag its models write their reasoning in (<c>reasoningTagStyle</c>: <c>think</c>, <c>reasoning</c>), or null for none.</param>
public sealed record CompatibleQuirks(bool SupportsTools, bool SupportsJsonSchema, bool StreamUsage, string? ReasoningTag)
{
    /// <summary>The quirks an instance's settings give.</summary>
    public static CompatibleQuirks Of(ProviderInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        bool Flag(string name) => !instance.Settings.TryGetValue(name, out var value) || !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
        var style = instance.Settings.TryGetValue("reasoningTagStyle", out var tag) ? tag : "none";
        return new CompatibleQuirks(Flag("supportsTools"), Flag("supportsJsonSchema"), Flag("streamUsage"), style is "think" or "reasoning" ? style : null);
    }

    /// <summary>What a listed chat model can do on the endpoint.</summary>
    public ModelCapabilities ChatCapabilities =>
        ModelCapabilities.Chat | ModelCapabilities.Streaming
        | (SupportsTools ? ModelCapabilities.Tools : ModelCapabilities.None)
        | (SupportsJsonSchema ? ModelCapabilities.StructuredOutput : ModelCapabilities.None)
        | (ReasoningTag is not null ? ModelCapabilities.Reasoning : ModelCapabilities.None);
}

/// <summary>
/// Any endpoint that speaks the OpenAI API, such as a local inference server or a gateway: it needs a base URL, takes
/// a key when the endpoint wants one, and lists models at <c>/models</c> where the endpoint can, otherwise the workspace
/// adds them by hand. Its settings describe what the endpoint does differently.
/// </summary>
public sealed class OpenAICompatibleProviderPlugin(OpenAIConnection connection) : IModelProviderPlugin, IChatModelFactory, IEmbeddingModelFactory
{
    /// <summary>The provider's id.</summary>
    public const string ProviderId = "openai-compatible";

    /// <summary>The key under which an estimated usage is marked approximate, in <see cref="UsageDetails.AdditionalCounts"/>.</summary>
    public const string ApproximateUsage = "prism.rag.approximate";

    /// <inheritdoc />
    public ModelProviderDescriptor Descriptor { get; } = new()
    {
        Id = ProviderId,
        DisplayName = "OpenAI-compatible endpoint",
        Capabilities = ModelCapabilities.Chat | ModelCapabilities.Streaming | ModelCapabilities.Tools | ModelCapabilities.StructuredOutput | ModelCapabilities.Reasoning | ModelCapabilities.Embedding,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "timeoutSeconds": { "type": "integer", "title": "Timeout (seconds)" },
                "requestsPerMinute": { "type": "integer", "title": "Requests a minute" },
                "tokensPerMinute": { "type": "integer", "title": "Tokens a minute" },
                "supportsTools": { "type": "boolean", "title": "Models can call tools" },
                "supportsJsonSchema": { "type": "boolean", "title": "Answers can be held to a JSON schema" },
                "streamUsage": { "type": "boolean", "title": "Streams report their usage" },
                "reasoningTagStyle": { "type": "string", "title": "Inline reasoning tags", "enum": ["none", "think", "reasoning"] }
              }
            }
            """),
    };

    /// <inheritdoc />
    public Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Endpoint is null
            ? Task.FromResult(ConnectionCheck.Failure("Enter the endpoint's base URL, such as http://localhost:8000/v1."))
            : OpenAIModels.CheckAsync(Client(instance), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken)
    {
        var quirks = CompatibleQuirks.Of(instance);
        try
        {
            return await OpenAIModels.ListAsync(Client(instance), name => OpenAIModels.FromName(name) is var kind && kind != ModelCapabilities.None ? kind : quirks.ChatCapabilities, cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentPortException exception) when (exception.InnerException is ClientResultException { Status: 404 or 405 })
        {
            // The endpoint has no listing: the workspace adds its models by hand.
            throw new NotSupportedException("The endpoint does not list its models.", exception);
        }
    }

    /// <inheritdoc />
    public IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var quirks = CompatibleQuirks.Of(instance);
        return new QuirksChatClient(new ErrorMappingChatClient(Client(instance, quirks.StreamUsage).GetChatClient(model.Name).AsIChatClient()), quirks);
    }

    /// <inheritdoc />
    public IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new OpenAIEmbeddingGenerator(Client(instance).GetEmbeddingClient(model.Name), model.Name, model.EmbeddingDimensions);
    }

    private global::OpenAI.OpenAIClient Client(ProviderInstance instance, bool streamUsage = true)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var endpoint = instance.Endpoint ?? throw new PermanentPortException("The instance has no base URL; an OpenAI-compatible endpoint needs one.");
        return connection.Client(instance, endpoint, streamUsage);
    }
}

/// <summary>
/// Makes up for what a compatible endpoint does differently: it splits reasoning written inline between tags from the
/// answer, and, where the endpoint reports no usage at the end of a stream, estimates the usage and marks it approximate.
/// </summary>
public sealed class QuirksChatClient(IChatClient inner, CompatibleQuirks quirks) : DelegatingChatClient(inner)
{
    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        if (quirks.ReasoningTag is { } tag)
        {
            foreach (var message in response.Messages)
            {
                message.Contents = [.. message.Contents.SelectMany(content => content is TextContent text ? ReasoningNormalizer.Normalize(text.Text, $"<{tag}>", $"</{tag}>") : [content])];
            }
        }

        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var sent = messages as IReadOnlyCollection<ChatMessage> ?? [.. messages];
        var normalizer = quirks.ReasoningTag is { } tag ? new ReasoningNormalizer($"<{tag}>", $"</{tag}>") : null;
        var reported = false;
        var written = 0;
        await foreach (var update in base.GetStreamingResponseAsync(sent, options, cancellationToken).ConfigureAwait(false))
        {
            reported |= update.Contents.OfType<UsageContent>().Any();
            written += update.Text.Length;
            if (normalizer is not null)
            {
                update.Contents = [.. update.Contents.SelectMany(content => content is TextContent text ? normalizer.Push(text.Text) : [content])];
            }

            yield return update;
        }

        if (normalizer?.Flush() is { Count: > 0 } rest)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [.. rest]);
        }

        if (!quirks.StreamUsage && !reported)
        {
            var input = Estimate(sent.Sum(message => message.Text.Length));
            var output = Estimate(written);
            var usage = new UsageDetails
            {
                InputTokenCount = input,
                OutputTokenCount = output,
                TotalTokenCount = input + output,
                AdditionalCounts = new() { [OpenAICompatibleProviderPlugin.ApproximateUsage] = 1 },
            };
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]);
        }
    }

    // A token for every three characters, rounded up: the platform's cautious estimate where nothing better is known.
    private static long Estimate(int characters) => (characters + 2) / 3;
}

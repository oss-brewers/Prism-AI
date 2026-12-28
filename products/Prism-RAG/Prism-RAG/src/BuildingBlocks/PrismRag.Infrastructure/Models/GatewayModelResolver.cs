using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.SharedKernel;
using Gateway = Prism.Gateway;

namespace PrismRag.Infrastructure.Models;

/// <summary>The settings of the resolver over Prism Gateway (<c>Prism:Rag:Models</c>).</summary>
public sealed class GatewayModelOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Models";

    /// <summary>The model target of a feature or of a prefix of features, for calls that name none (L01, section 5).</summary>
    public Dictionary<string, string> Features { get; init; } = new(StringComparer.Ordinal);

}


/// <summary>
/// The knowledge side's <see cref="IModelResolver"/> over Prism Gateway (L01, section 5; C2.1): every call is a
/// <see cref="Gateway.ModelRequest"/> for the ambient tenant. A target is <c>route:&lt;name&gt;</c>,
/// <c>default:&lt;kind&gt;</c> or <c>connection/model</c>; the platform's stored <c>model@instance@provider</c> is read as
/// <c>instance/model</c>, with a warning. A call that names no target takes the target of its feature's longest matching
/// prefix in <see cref="GatewayModelOptions.Features"/>, then the tenant's default for the kind. The gateway's refusals
/// pass through with their codes and whether they may pass; the gateway retries, Prism-RAG does not.
/// </summary>
/// <param name="gateway">The gateway.</param>
/// <param name="catalogue">The gateway's catalogue.</param>
/// <param name="context">The caller, whose tenant every call is for.</param>
/// <param name="options">The settings.</param>
/// <param name="logger">The log, for stored references in the platform's form.</param>
public sealed partial class GatewayModelResolver(
    Gateway.IModelGateway gateway,
    Gateway.IModelCatalogue catalogue,
    IKnowledgeContext context,
    GatewayModelOptions options,
    ILogger<GatewayModelResolver> logger) : IModelResolver
{
    /// <inheritdoc />
    public async ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken = default)
    {
        var request = Request(use, target, ModelKind.Chat);
        return new RefusalTranslatingChatClient(await CallAsync(() => gateway.GetChatClientAsync(request, cancellationToken)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken = default)
    {
        var request = Request(use, target, ModelKind.Embedding);
        return await CallAsync(() => gateway.GetEmbeddingGeneratorAsync(request, cancellationToken)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken = default)
    {
        var request = Request(use, target, ModelKind.Rerank);
        return new GatewayReranker(await CallAsync(() => gateway.GetRerankerAsync(request, cancellationToken)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken = default)
    {
        var tenant = Tenant();
        var parsed = Target(target, null, kind);
        var route = await CallAsync(() => catalogue.ResolveAsync(tenant, parsed, [], cancellationToken)).ConfigureAwait(false);
        var first = route.Models.Count > 0 ? route.Models[0] : throw Unavailable(ModelErrorCodes.NotConfigured, $"No model is configured for {parsed}.", retryable: false);
        return new ModelFacts(first.Reference.ToString(), kind, Describe(first));
    }

    /// <summary>The request of a call: the ambient tenant, the target, the feature with its lane and tags, the deadline.</summary>
    internal Gateway.ModelRequest Request(ModelUse use, string? target, ModelKind kind)
    {
        ArgumentNullException.ThrowIfNull(use);
        return new Gateway.ModelRequest
        {
            Tenant = Tenant(),
            Target = Target(target, use.Feature, kind),
            Use = new Gateway.ModelUse(use.Feature)
            {
                Lane = use.Lane == ModelLane.Background ? Gateway.ModelLane.Background : Gateway.ModelLane.Interactive,
                Tags = new Gateway.ModelCallTags { ResourceId = use.ResourceId, RunId = use.RunId, SessionId = use.SessionId, UserId = use.UserId ?? context.User },
            },
            Requires = Requires(use.Requires),
            Deadline = use.Deadline,
        };
    }

    /// <summary>The gateway's target for a written one, or for the feature's default when none is written.</summary>
    internal Gateway.ModelTarget Target(string? target, string? feature, ModelKind kind)
    {
        var text = target ?? (feature is null ? null : FeatureTarget(feature));
        if (text is null)
        {
            return new Gateway.ModelTarget.Default(GatewayKind(kind));
        }

        if (!Abstractions.Models.ModelTarget.IsValid(text))
        {
            throw Unavailable(ModelErrorCodes.TargetInvalid, $"'{text}' is not a model target: write route:<name>, default:<kind> or connection/model.", retryable: false);
        }

        if (text.StartsWith("route:", StringComparison.Ordinal))
        {
            return new Gateway.ModelTarget.Route(text["route:".Length..]);
        }

        if (text.StartsWith("default:", StringComparison.Ordinal))
        {
            return text["default:".Length..] switch
            {
                "chat" or "grader" => new Gateway.ModelTarget.Default(Gateway.ModelKind.Chat),
                "embedding" => new Gateway.ModelTarget.Default(Gateway.ModelKind.Embedding),
                "rerank" => new Gateway.ModelTarget.Default(Gateway.ModelKind.Rerank),
                var other => throw Unavailable(ModelErrorCodes.CapabilityMissing, $"Prism Gateway serves no default model of the kind '{other}'.", retryable: false),
            };
        }

        if (Abstractions.Models.ModelTarget.IsStoredReference(text))
        {
            // model@instance@provider, the platform's stored form: the instance is the connection.
            var parts = text.Split('@');
            var translated = $"{parts[^2]}/{string.Join('@', parts[..^2])}";
            LogStoredReference(logger, text, translated);
            return new Gateway.ModelTarget.Model(Gateway.ModelRef.Parse(translated));
        }

        return new Gateway.ModelTarget.Model(Gateway.ModelRef.Parse(text));
    }

    /// <summary>The target of a feature's longest matching prefix, or null.</summary>
    internal string? FeatureTarget(string feature) =>
        options.Features.Where(pair => feature == pair.Key || feature.StartsWith(pair.Key.EndsWith('.', StringComparison.Ordinal) ? pair.Key : pair.Key + ".", StringComparison.Ordinal))
            .OrderByDescending(pair => pair.Key.Length).Select(pair => pair.Value).FirstOrDefault();

    /// <summary>The ambient tenant; a call outside a tenant's scope is refused.</summary>
    internal string Tenant() =>
        context.Current is { } tenant ? tenant.ToString()
        : context.IsSystem ? Gateway.GatewayTenants.System
        : throw new InvalidOperationException("A model is called in a tenant's scope; this call has none.");

    /// <summary>The knowledge side's description of a model the gateway describes.</summary>
    internal static ModelDescriptor Describe(Gateway.ModelDescriptor model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var capabilities = model.Kind switch
        {
            Gateway.ModelKind.Embedding => ModelCapabilities.Embedding,
            Gateway.ModelKind.Rerank => ModelCapabilities.Rerank,
            _ => ModelCapabilities.Chat,
        };
        foreach (var (gatewayFlag, flag) in _capabilities)
        {
            if (model.Capabilities.HasFlag(gatewayFlag))
            {
                capabilities |= flag;
            }
        }

        return new ModelDescriptor(model.Reference.ToString(), capabilities, model.ContextWindow, model.MaxOutputTokens, model.EmbeddingDimensions, model.ShortenedDimensions.Count > 0 ? model.ShortenedDimensions : null, model.TokenizerId);
    }

    private static readonly (Gateway.ModelCapabilities Gateway, ModelCapabilities Knowledge)[] _capabilities =
    [
        (Gateway.ModelCapabilities.Streaming, ModelCapabilities.Streaming),
        (Gateway.ModelCapabilities.Tools, ModelCapabilities.Tools),
        (Gateway.ModelCapabilities.StructuredOutput, ModelCapabilities.StructuredOutput),
        (Gateway.ModelCapabilities.ImageInput, ModelCapabilities.Vision),
        (Gateway.ModelCapabilities.Reasoning, ModelCapabilities.Reasoning),
    ];

    private static Gateway.ModelCapabilities Requires(ModelCapabilities required) =>
        _capabilities.Where(pair => required.HasFlag(pair.Knowledge)).Aggregate(Gateway.ModelCapabilities.None, (all, pair) => all | pair.Gateway);

    private static Gateway.ModelKind GatewayKind(ModelKind kind) => kind switch
    {
        ModelKind.Embedding => Gateway.ModelKind.Embedding,
        ModelKind.Rerank => Gateway.ModelKind.Rerank,
        _ => Gateway.ModelKind.Chat,
    };

    // A refusal of the gateway passes with its code, and with whether it may pass.
    private static async ValueTask<T> CallAsync<T>(Func<ValueTask<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Gateway.ModelException refused)
        {
            throw Unavailable(refused.Code, refused.Message, refused.Retryable, refused);
        }
    }

    private static ModelUnavailableException Unavailable(string code, string message, bool retryable, Exception? inner = null)
    {
        var error = (code is Gateway.GatewayErrorCodes.ModelUnknown or Gateway.GatewayErrorCodes.ConnectionUnknown or Gateway.GatewayErrorCodes.RouteUnknown
            ? Error.NotFound(code, message)
            : retryable ? Error.DependencyFailed(code, message) : Error.Unprocessable(code, message)).WithMetadata("retryable", retryable);
        return new ModelUnavailableException(error, inner);
    }

    /// <summary>
    /// A chat client whose calls pass the gateway's refusals as the client's acquisition does: a refusal while the model
    /// answers or streams (a capability it lacks, a response it could not read) is a <see cref="ModelUnavailableException"/>
    /// with its code, which the modules catch, and not an exception of the gateway's that ends a stream with no error.
    /// </summary>
    private sealed class RefusalTranslatingChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Gateway.ModelException refused)
            {
                throw Unavailable(refused.Code, refused.Message, refused.Retryable, refused);
            }
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            IAsyncEnumerator<ChatResponseUpdate> updates;
            try
            {
                updates = base.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
            catch (Gateway.ModelException refused)
            {
                throw Unavailable(refused.Code, refused.Message, refused.Retryable, refused);
            }

            await using (updates.ConfigureAwait(false))
            {
                while (true)
                {
                    try
                    {
                        if (!await updates.MoveNextAsync().ConfigureAwait(false))
                        {
                            yield break;
                        }
                    }
                    catch (Gateway.ModelException refused)
                    {
                        throw Unavailable(refused.Code, refused.Message, refused.Retryable, refused);
                    }

                    yield return updates.Current;
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A stored model reference in the platform's form, {Reference}, is read as {Translated}; save the setting again to write it in the gateway's form.")]
    private static partial void LogStoredReference(ILogger logger, string reference, string translated);

    /// <summary>The knowledge side's reranker over the gateway's.</summary>
    private sealed class GatewayReranker(Gateway.IReranker inner) : IReranker
    {
        public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await CallAsync(() => inner.RerankAsync(query, documents, options?.TopN, cancellationToken)).ConfigureAwait(false);
            return [.. response.Results.Select(result => new RerankScore(result.Index, result.Score))];
        }
    }
}

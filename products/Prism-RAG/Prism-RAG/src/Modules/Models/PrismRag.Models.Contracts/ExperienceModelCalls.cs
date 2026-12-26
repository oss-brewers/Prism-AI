using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;

namespace PrismRag.Models.Contracts;

/// <summary>
/// The experience modules' model calls over the knowledge side's <see cref="IModelResolver"/>, which is Prism Gateway's
/// resolver from C2.3: the platform resolver's shapes, so that the modules that leave in C3.3 keep their code. A stored
/// reference <c>model@instance@provider</c> reaches the gateway as <c>instance/model</c>; a refusal is the platform's
/// <see cref="ModelResolutionException"/> with the gateway's code.
/// </summary>
public static class ExperienceModelCalls
{
    /// <summary>A chat client for a stored reference, or the feature's default when none is given.</summary>
    public static ValueTask<IChatClient> GetChatClientAsync(this IModelResolver models, ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        CallAsync(() => models.ChatAsync(use, model?.ToString(), cancellationToken));

    /// <summary>An embedding generator for a stored reference, or the feature's default.</summary>
    public static ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(this IModelResolver models, ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        CallAsync(() => models.EmbeddingAsync(use, model?.ToString(), cancellationToken));

    /// <summary>A reranker for a stored reference, or the feature's default.</summary>
    public static ValueTask<IReranker> GetRerankerAsync(this IModelResolver models, ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
        CallAsync(() => models.RerankerAsync(use, model?.ToString(), cancellationToken));

    /// <summary>What a stored reference's model is.</summary>
    public static async ValueTask<ModelDescriptor> DescribeAsync(this IModelResolver models, ModelRef model, CancellationToken cancellationToken = default) =>
        (await CallAsync(() => models.DescribeAsync(model.ToString(), ModelKind.Chat, cancellationToken)).ConfigureAwait(false)).Descriptor;

    /// <summary>
    /// The tenant's default model of a capability, as a stored reference: the gateway's <c>connection/model</c> written
    /// <c>model@connection@gateway</c>, which the gateway's resolver reads back as <c>connection/model</c>.
    /// </summary>
    public static async ValueTask<ModelRef> ResolveDefaultAsync(this IModelResolver models, ModelCapabilities capability, CancellationToken cancellationToken = default)
    {
        var kind = capability.HasFlag(ModelCapabilities.Embedding) ? ModelKind.Embedding : capability.HasFlag(ModelCapabilities.Rerank) ? ModelKind.Rerank : ModelKind.Chat;
        var facts = await CallAsync(() => models.DescribeAsync(null, kind, cancellationToken)).ConfigureAwait(false);
        var slash = facts.Reference.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 ? new ModelRef(facts.Reference[(slash + 1)..], facts.Reference[..slash], GatewayProvider) : ModelRef.Parse(facts.Reference);
    }

    /// <summary>The provider part of a stored reference that names a model of Prism Gateway.</summary>
    public const string GatewayProvider = "gateway";

    private static async ValueTask<T> CallAsync<T>(Func<ValueTask<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (ModelUnavailableException refused)
        {
            throw new ModelResolutionException(refused.Error);
        }
    }
}

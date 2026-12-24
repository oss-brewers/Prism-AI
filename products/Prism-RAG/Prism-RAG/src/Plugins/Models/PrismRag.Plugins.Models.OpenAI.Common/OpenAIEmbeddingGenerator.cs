using Microsoft.Extensions.AI;
using OpenAI.Embeddings;

namespace PrismRag.Plugins.Models.OpenAI.Common;

/// <summary>
/// An embedding generator over the SDK's embedding client. It puts the vectors in the order of the inputs by the index
/// the provider marks each with, whatever order the provider lists them in, and reports the usage. An empty request is
/// refused before it is sent, and the SDK's errors are mapped to the port failures.
/// </summary>
public sealed class OpenAIEmbeddingGenerator(EmbeddingClient client, string model, int? defaultDimensions) : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly EmbeddingGeneratorMetadata _metadata = new("openai", null, model, defaultDimensions);

    /// <inheritdoc />
    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, Microsoft.Extensions.AI.EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var inputs = values as IReadOnlyList<string> ?? [.. values];
        if (inputs.Count == 0)
        {
            throw new ArgumentException("An embedding request needs at least one input.", nameof(values));
        }

        // A width is sent only when it is asked for: a model that cannot shorten its vectors refuses one.
        var request = new global::OpenAI.Embeddings.EmbeddingGenerationOptions { Dimensions = options?.Dimensions };
        try
        {
            var result = (await client.GenerateEmbeddingsAsync(inputs, request, cancellationToken).ConfigureAwait(false)).Value;
            var vectors = new Embedding<float>[inputs.Count];
            foreach (var item in result)
            {
                vectors[item.Index] = new Embedding<float>(item.ToFloats()) { ModelId = result.Model };
            }

            if (vectors.Any(vector => vector is null))
            {
                throw new InvalidOperationException($"The provider returned {result.Count} vectors for {inputs.Count} inputs.");
            }

            return new GeneratedEmbeddings<Embedding<float>>(vectors)
            {
                Usage = result.Usage is { } usage ? new UsageDetails { InputTokenCount = usage.InputTokenCount, TotalTokenCount = usage.TotalTokenCount } : null,
            };
        }
        catch (Exception exception) when (OpenAIErrorMapper.Map(exception, cancellationToken) is { } mapped)
        {
            throw mapped;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is not null ? null
            : serviceType == typeof(EmbeddingGeneratorMetadata) ? _metadata
            : serviceType.IsInstanceOfType(this) ? this
            : serviceType.IsInstanceOfType(client) ? client
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}

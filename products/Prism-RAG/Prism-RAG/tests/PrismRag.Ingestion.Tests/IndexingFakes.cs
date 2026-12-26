using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Ingestion.Indexing;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>Models of a test: every embedding model is the hash generator of the width given, and says it reads the tokens given.</summary>
internal sealed class FakeModels(int dimensions = 16, int? contextWindow = null) : IPlatformModelResolver
{
    public HashEmbeddingGenerator Generator { get; } = new(dimensions);

    /// <summary>The tokens the model says it reads.</summary>
    public int? ContextWindow { get; set; } = contextWindow;

    /// <summary>The requests made to the model: one list of texts each.</summary>
    public ConcurrentQueue<IReadOnlyList<string>> Calls { get; } = new();

    public ConcurrentQueue<ModelUse> Uses { get; } = new();

    /// <summary>The model requests still to fail, for a reason that may pass.</summary>
    public StrongBox<int> FailuresLeft { get; } = new(0);

    /// <summary>When set, no model can be used, as for an instance that was deleted.</summary>
    public bool Unavailable { get; set; }

    /// <summary>When set, the model answers one vector fewer than it was asked for.</summary>
    public bool DropsOne { get; set; }

    public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        if (Unavailable)
        {
            throw new ModelResolutionException("The instance main was deleted.");
        }

        Uses.Enqueue(use);
        return ValueTask.FromResult<IEmbeddingGenerator<string, Embedding<float>>>(new Recording(Generator, Calls, FailuresLeft, () => DropsOne));
    }

    public ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new ModelDescriptor(model.Model, ModelCapabilities.Embedding, ContextWindow: ContextWindow, EmbeddingDimensions: dimensions));

    /// <summary>The chat model, for vision enhancement; none unless the test sets one.</summary>
    public IChatClient? Chat { get; set; }

    /// <summary>The speech-to-text model; none unless the test sets one.</summary>
    public ISpeechToText? Speech { get; set; }

    public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Uses.Enqueue(use);
        return Chat is { } chat ? ValueTask.FromResult(chat) : throw new ModelResolutionException("No chat model is configured.");
    }

    public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
    {
        Uses.Enqueue(use);
        return Speech is { } speech ? ValueTask.FromResult(speech) : throw new ModelResolutionException("No speech-to-text model is configured.");
    }

    public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => this;

    private sealed class Recording(HashEmbeddingGenerator inner, ConcurrentQueue<IReadOnlyList<string>> calls, StrongBox<int> failuresLeft, Func<bool> dropsOne) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref failuresLeft.Value) >= 0)
            {
                throw new PrismRag.Abstractions.Errors.TransientPortException("The embedding model is busy.");
            }

            var texts = values.ToList();
            calls.Enqueue(texts);
            return dropsOne() ? inner.GenerateAsync(texts.Skip(1), options, cancellationToken) : inner.GenerateAsync(texts, options, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

        public void Dispose()
        {
        }
    }
}

/// <summary>An embedding cache in memory, for tests without a database.</summary>
internal sealed class MemoryEmbeddingCache : IEmbeddingCache
{
    private readonly ConcurrentDictionary<(string Model, string Hash), float[]> _vectors = new();

    public int Count => _vectors.Count;

    public Task<Dictionary<string, float[]>> GetAsync(string modelKey, IReadOnlyCollection<string> hashes, CancellationToken cancellationToken) =>
        Task.FromResult(hashes.Distinct(StringComparer.Ordinal).Where(hash => _vectors.ContainsKey((modelKey, hash))).ToDictionary(hash => hash, hash => _vectors[(modelKey, hash)], StringComparer.Ordinal));

    public Task PutAsync(string modelKey, IReadOnlyDictionary<string, float[]> vectors, CacheOwner? owner, CancellationToken cancellationToken)
    {
        foreach (var (hash, vector) in vectors)
        {
            _vectors.TryAdd((modelKey, hash), vector);
        }

        return Task.CompletedTask;
    }
}

internal static class IndexingServices
{
    /// <summary>What the Indexer needs besides the documents, the blob store and the search index: the models, a cache and the switch, with no guard delay.</summary>
    public static IServiceCollection AddIndexing(this IServiceCollection services, IPlatformModelResolver models, IEmbeddingCache? cache = null)
    {
        // Scoped, as the Models module registers the gateway, so that a node that reads it from the root provider fails here as it does in a host.
        services.AddScoped(_ => models);
        services.AddSingleton(cache ?? new MemoryEmbeddingCache());
        services.AddSingleton(new IndexingOptions { GuardDelay = TimeSpan.Zero });
        services.AddScoped(provider => new ChunkEmbedder(provider.GetRequiredService<IPlatformModelResolver>(), provider.GetRequiredService<IEmbeddingCache>()));
        services.AddScoped<GenerationSwitcher>();
        services.AddSingleton(TimeProvider.System);
        return services;
    }
}

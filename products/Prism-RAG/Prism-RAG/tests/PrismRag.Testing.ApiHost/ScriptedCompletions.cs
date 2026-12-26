using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Testing.ApiHost;

/// <summary>
/// The answers of assistants scripted on an API test host: each completion takes the next <see cref="ScriptedChatClient"/>
/// of <see cref="Chats"/>, and retrieval answers from <see cref="Knowledge"/> unless <see cref="ScriptRetrieval"/> is off.
/// Everything else, the citations' embeddings included, is the real product. <see cref="Configure"/> applies it to the host's builder.
/// </summary>
public sealed class ScriptedCompletions
{
    /// <summary>The feature the completion service counts its model calls against.</summary>
    public const string CompletionFeature = "chat.completion";

    private int _chatRequests;

    /// <summary>The features whose chat clients are scripted: completions, and any other a test adds, such as vision enhancement.</summary>
    public ISet<string> Features { get; } = new HashSet<string>(StringComparer.Ordinal) { CompletionFeature };

    /// <summary>The chat clients the next completions take, in order; usually <see cref="ScriptedChatClient"/>s.</summary>
    public ConcurrentQueue<IChatClient> Chats { get; } = new();

    /// <summary>The speech-to-text model every request for one is given; the deployment's own when not set.</summary>
    public ISpeechToText? Speech { get; set; }

    /// <summary>The text-to-speech model every request for one is given; the deployment's own when not set.</summary>
    public ITextToSpeech? TextToSpeech { get; set; }

    /// <summary>The web search providers the host has besides its plugins'.</summary>
    public IList<IWebSearchProvider> WebSearch { get; } = [];

    /// <summary>The rerank model every request for one is given; the deployment's own when not set.</summary>
    public IReranker? Reranker { get; set; }

    /// <summary>How many completions asked for a chat client.</summary>
    public int ChatRequests => Volatile.Read(ref _chatRequests);

    /// <summary>What retrieval answers.</summary>
    public ScriptedKnowledge Knowledge { get; } = new();

    /// <summary>Whether retrieval answers from <see cref="Knowledge"/> (the default) or is the product's own, over ingested documents.</summary>
    public bool ScriptRetrieval { get; init; } = true;

    /// <summary>The context window the chat model states; its own when null.</summary>
    public int? ContextWindow { get; set; }

    /// <summary>The plugins the host needs: the standard analyser, which the citations analyse answers with.</summary>
    public static IReadOnlyList<System.Reflection.Assembly> Plugins { get; } = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly];

    /// <summary>The settings that enable <see cref="Plugins"/>.</summary>
    public static IReadOnlyDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>
    {
        ["Prism:Rag:Plugins:Load:Enabled:5"] = "analysis.standard",
    };

    /// <summary>Replaces the host's model resolver and retrieval with the scripted ones.</summary>
    public void Configure(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var resolver = services.Last(descriptor => descriptor.ServiceType == typeof(IPlatformModelResolver));
        services.Remove(resolver);
        services.AddScoped<IPlatformModelResolver>(provider => new ScriptedChatResolver((IPlatformModelResolver)ActivatorUtilities.CreateInstance(provider, resolver.ImplementationType!), this));
        services.AddScoped<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
        services.AddSingleton<IEnumerable<IWebSearchProvider>>(provider => WebSearch);
        if (ScriptRetrieval)
        {
            services.RemoveAll<IRetrievalService>();
            services.AddScoped<IRetrievalService>(_ => Knowledge);
        }
    }

    /// <summary>Queues a chat client that answers with the text; it reports the tokens it counted as its usage.</summary>
    public ScriptedChatClient Answer(string text)
    {
        var client = new ScriptedChatClient().Reply(text);
        Chats.Enqueue(client);
        return client;
    }

    /// <summary>Queues a chat client that streams the answer in the chunks given.</summary>
    public ScriptedChatClient AnswerStreaming(params string[] chunks)
    {
        var client = new ScriptedChatClient().ReplyStreaming(chunks);
        Chats.Enqueue(client);
        return client;
    }

    /// <summary>Clears the script between tests.</summary>
    public void Reset()
    {
        Chats.Clear();
        Knowledge.Reset();
        ContextWindow = null;
        Interlocked.Exchange(ref _chatRequests, 0);
    }

    private sealed class ScriptedChatResolver(IPlatformModelResolver inner, ScriptedCompletions script) : IPlatformModelResolver
    {
        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(use);
            if (!script.Features.Contains(use.Feature))
            {
                return inner.GetChatClientAsync(model, use, cancellationToken);
            }

            Interlocked.Increment(ref script._chatRequests);
            return script.Chats.TryDequeue(out var client)
                ? ValueTask.FromResult<IChatClient>(new Undisposed(client))
                : throw new InvalidOperationException("The test scripted no answer.");
        }

        public async ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default)
        {
            var descriptor = await inner.DescribeAsync(model, cancellationToken).ConfigureAwait(false);
            return script.ContextWindow is { } window ? descriptor with { ContextWindow = window } : descriptor;
        }

        public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => new ScriptedChatResolver(inner.InWorkspace(owningWorkspace), script);

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetEmbeddingGeneratorAsync(model, use, cancellationToken);

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            script.Reranker is { } reranker ? ValueTask.FromResult(reranker) : inner.GetRerankerAsync(model, use, cancellationToken);

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            script.Speech is { } speech ? ValueTask.FromResult(speech) : inner.GetSpeechToTextAsync(model, use, cancellationToken);

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            script.TextToSpeech is { } speaker ? ValueTask.FromResult(speaker) : inner.GetTextToSpeechAsync(model, use, cancellationToken);

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetDocumentOcrAsync(model, use, cancellationToken);

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => inner.ResolveDefaultAsync(capability, cancellationToken);
    }

    // The service disposes the client it was given; the test reads its requests afterwards.
    private sealed class Undisposed(IChatClient inner) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            inner.GetResponseAsync(messages, options, cancellationToken);

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            inner.GetStreamingResponseAsync(messages, options, cancellationToken);

        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

        public void Dispose()
        {
        }
    }
}

/// <summary>A retrieval service that answers from a script and records what it was asked.</summary>
public sealed class ScriptedKnowledge : IRetrievalService
{
    private readonly ConcurrentQueue<RetrievalRequest> _requests = new();

    /// <summary>The passages every retrieval finds.</summary>
    public IReadOnlyList<RankedChunk> Chunks { get; set; } = [];

    /// <summary>The failure every retrieval answers with, when set.</summary>
    public Error? Failure { get; set; }

    /// <summary>The retrievals asked for.</summary>
    public IReadOnlyList<RetrievalRequest> Requests => [.. _requests];

    /// <summary>A passage of a document of its own.</summary>
    public static RankedChunk Chunk(string id, string text, string name = "Leave policy.pdf", double relevance = 0.9) =>
        new(id, "text", text, null, DocumentId.New(), name, DatasetId.New(), [1], null, null, [], null, null, relevance, 0.5, 0.5, 0);

    /// <summary>Clears the script.</summary>
    public void Reset()
    {
        Chunks = [];
        Failure = null;
        _requests.Clear();
    }

    /// <inheritdoc />
    public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        _requests.Enqueue(request);
        var documents = Chunks.GroupBy(chunk => chunk.Document)
            .Select(group => new DocumentAggregate(group.Key, group.First().DocumentName, group.First().Dataset, group.Count(), group.Max(chunk => chunk.Relevance))).ToList();
        return Task.FromResult(Failure is { } failure ? (Result<RetrievalResponse>)failure : new RetrievalResponse(Chunks, documents, Chunks.Count, null));
    }

    /// <inheritdoc />
    public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
}

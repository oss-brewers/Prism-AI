using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Models;
using PrismRag.Client;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Conversations.Tests;

/// <summary>
/// The API host of <see cref="ConversationsHost"/> with the answers' model and retrieval scripted: each completion takes
/// the next <see cref="ScriptedChatClient"/> of <see cref="Chats"/>, and retrieval answers from <see cref="Knowledge"/>.
/// Everything else, the citations' embeddings included, is the real product.
/// </summary>
public class CompletionsHost(PostgresFixture server) : ConversationsHost(server)
{
    /// <summary>The chat clients the next completions take, in order.</summary>
    public ConcurrentQueue<ScriptedChatClient> Chats { get; } = new();

    /// <summary>How many completions asked for a chat client.</summary>
    public int ChatRequests => Volatile.Read(ref _chatRequests);

    /// <summary>What retrieval answers.</summary>
    public ScriptedKnowledge Knowledge { get; } = new();

    /// <summary>The context window the chat model states; its own when null.</summary>
    public int? ContextWindow { get; set; }

    private int _chatRequests;

    /// <summary>The settings of the host, such as the completion options.</summary>
    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["PrismRag:Conversations:Completions:DisconnectGrace"] = "00:00:00.200",
    };

    protected override ApiTestHostOptions Options => new()
    {
        // The citations analyse the answer with the standard analyser.
        Settings = new Dictionary<string, string?>(Settings) { ["PrismRag:Plugins:Load:Enabled:5"] = "analysis.standard" },
        Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
        Configure = builder =>
        {
            var services = builder.Services;
            var resolver = services.Last(descriptor => descriptor.ServiceType == typeof(IModelResolver));
            services.Remove(resolver);
            services.AddScoped<IModelResolver>(provider => new ScriptedChatResolver((IModelResolver)ActivatorUtilities.CreateInstance(provider, resolver.ImplementationType!), this));
            services.RemoveAll<IRetrievalService>();
            services.AddScoped<IRetrievalService>(_ => Knowledge);
        },
    };

    /// <summary>Queues a chat client that answers with the text; it reports the tokens it counted as its usage.</summary>
    public ScriptedChatClient Answer(string text)
    {
        var client = new ScriptedChatClient().Reply(text);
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

    /// <summary>An assistant of the client's, with the settings given.</summary>
    public static async Task<string> AssistantAsync(PrismRagClient client, object settings)
    {
        var (status, body, _) = await SendAsync(client, HttpMethod.Post, "api/v1/assistants", settings);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    /// <summary>Asks for an answer and reads the whole event stream.</summary>
    public static async Task<(HttpStatusCode Status, string? ContentType, IReadOnlyList<CompletionStreamEvent> Events, string Body)> StreamAsync(PrismRagClient client, string assistant, object request, string? lastEventId = null)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/assistants/{assistant}/completions", UriKind.Relative)) { Content = JsonContent.Create(request) };
        if (lastEventId is not null)
        {
            message.Headers.Add("Last-Event-ID", lastEventId);
        }

        using var response = await client.Http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, response.Content.Headers.ContentType?.MediaType, CompletionStreamEvent.Parse(body), body);
    }

    private sealed class ScriptedChatResolver(IModelResolver inner, CompletionsHost host) : IModelResolver
    {
        public ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
        {
            if (use.Feature != "chat.completion")
            {
                return inner.GetChatClientAsync(model, use, cancellationToken);
            }

            Interlocked.Increment(ref host._chatRequests);
            return host.Chats.TryDequeue(out var client)
                ? ValueTask.FromResult<IChatClient>(new Undisposed(client))
                : throw new InvalidOperationException("The test scripted no answer.");
        }

        public async ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default)
        {
            var descriptor = await inner.DescribeAsync(model, cancellationToken);
            return host.ContextWindow is { } window ? descriptor with { ContextWindow = window } : descriptor;
        }

        public IModelResolver InWorkspace(WorkspaceId owningWorkspace) => new ScriptedChatResolver(inner.InWorkspace(owningWorkspace), host);

        public ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetEmbeddingGeneratorAsync(model, use, cancellationToken);

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetRerankerAsync(model, use, cancellationToken);

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetSpeechToTextAsync(model, use, cancellationToken);

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetTextToSpeechAsync(model, use, cancellationToken);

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

/// <summary>One event read from a completion stream.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Data">Its data.</param>
public sealed record CompletionStreamEvent(string Id, string Name, JsonElement Data)
{
    public static IReadOnlyList<CompletionStreamEvent> Parse(string body)
    {
        var events = new List<CompletionStreamEvent>();
        foreach (var block in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string? id = null, name = null;
            var data = new List<string>();
            foreach (var line in block.Split('\n'))
            {
                if (line.StartsWith("id: ", StringComparison.Ordinal))
                {
                    id = line[4..];
                }
                else if (line.StartsWith("event: ", StringComparison.Ordinal))
                {
                    name = line[7..];
                }
                else if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    data.Add(line[6..]);
                }
            }

            if (id is not null && name is not null)
            {
                events.Add(new CompletionStreamEvent(id, name, JsonDocument.Parse(string.Join('\n', data)).RootElement.Clone()));
            }
        }

        return events;
    }
}

/// <summary>A retrieval service that answers from a script and records what it was asked.</summary>
public sealed class ScriptedKnowledge : IRetrievalService
{
    private readonly ConcurrentQueue<RetrievalRequest> _requests = new();

    public IReadOnlyList<RankedChunk> Chunks { get; set; } = [];

    public Error? Failure { get; set; }

    public IReadOnlyList<RetrievalRequest> Requests => [.. _requests];

    public void Reset()
    {
        Chunks = [];
        Failure = null;
        _requests.Clear();
    }

    public static RankedChunk Chunk(string id, string text, string name = "Leave policy.pdf", double relevance = 0.9) =>
        new(id, "text", text, null, DocumentId.New(), name, DatasetId.New(), [1], null, null, [], null, null, relevance, 0.5, 0.5, 0);

    public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        _requests.Enqueue(request);
        return Task.FromResult(Failure is { } failure ? (Result<RetrievalResponse>)failure : new RetrievalResponse(Chunks, [], Chunks.Count, null));
    }

    public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
}

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Evaluation;

/// <summary>
/// The answer model of an offline run: it answers with the sentence of the supplied passages that shares the most words
/// with the question, cited as the citation instruction asks, and declines when no passage shares at least half the
/// question's words. It makes the pipeline's own work measurable — retrieval, the context, citations, the empty
/// response — without a model, and is no measure of a model's quality, which a run that records does.
/// </summary>
public sealed partial class ExtractiveChatClient : IChatClient
{
    /// <summary>What the model says when the passages do not hold the answer.</summary>
    public const string Decline = "The documents do not hold the answer to this question.";

    /// <summary>The share of the question's content words a passage must hold to be answered from.</summary>
    public const double Overlap = 0.5;

    /// <summary>The answer to a question from the knowledge in the instructions.</summary>
    public static string Answer(string instructions, string question)
    {
        var asked = LexicalJudge.ContentWords(question).Distinct(StringComparer.Ordinal).ToList();
        // The sentence that shares the most of the question's words; of sentences that share as many, the one that says
        // the most, so that a fact is chosen over a heading that only names its subject.
        var best = (Score: 0.0, Length: 0, Text: string.Empty, Source: string.Empty);
        foreach (Match source in SourceBlock().Matches(instructions))
        {
            var passage = System.Net.WebUtility.HtmlDecode(source.Groups["text"].Value);
            foreach (var sentence in Sentences.Of(passage))
            {
                var words = Words.Of(sentence.Text).ToHashSet(StringComparer.Ordinal);
                var score = asked.Count == 0 ? 0 : (double)asked.Count(words.Contains) / asked.Count;
                var length = LexicalJudge.ContentWords(sentence.Text).Count;
                if (score > best.Score || (score > 0 && score == best.Score && length > best.Length))
                {
                    best = (score, length, sentence.Text, source.Groups["id"].Value);
                }
            }
        }

        if (best.Score < Overlap)
        {
            return Decline;
        }

        var text = best.Text.TrimEnd('.', '!', '?', ' ');
        return $"{text} [ID:{best.Source}].";
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        // The knowledge may come as instructions in the options, as the agent framework passes them, or in a message.
        var list = messages.ToList();
        var last = list.FindLastIndex(message => message.Role == ChatRole.User);
        var question = last >= 0 ? list[last].Text : string.Empty;
        var instructions = string.Join("\n", new[] { options?.Instructions ?? string.Empty }.Concat(list.Where((_, index) => index != last).Select(message => message.Text)));
        var answer = Answer(instructions, question);
        var message = new ChatMessage(ChatRole.Assistant, [new TextContent(answer)]);
        return Task.FromResult(new ChatResponse(message)
        {
            ModelId = "extractive",
            FinishReason = ChatFinishReason.Stop,
            Usage = new UsageDetails { InputTokenCount = instructions.Length / 4, OutputTokenCount = answer.Length / 4 },
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType?.IsInstanceOfType(this) == true ? this : null;

    public void Dispose()
    {
    }

    [GeneratedRegex("<source id=\"(?<id>\\d+)\"[^>]*>(?<text>.*?)</source>", RegexOptions.Singleline)]
    private static partial Regex SourceBlock();
}

/// <summary>
/// Records the embeddings a model gives, across every generator the host asks for, to save them as the recording a
/// replay answers from (<see cref="RecordedEmbeddingGenerator"/>).
/// </summary>
public sealed class EmbeddingRecorder
{
    private readonly Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <summary>How many texts were recorded.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _vectors.Count;
            }
        }
    }

    /// <summary>A generator that passes to the one given and records what it gives.</summary>
    public IEmbeddingGenerator<string, Embedding<float>> Wrap(IEmbeddingGenerator<string, Embedding<float>> inner) => new Recording(inner, this);

    /// <summary>Saves what was recorded; nothing is written when nothing was.</summary>
    public void Save(string path)
    {
        List<KeyValuePair<string, float[]>> vectors;
        lock (_gate)
        {
            vectors = [.. _vectors];
        }

        if (vectors.Count == 0)
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        RecordedEmbeddingGenerator.Save(file, vectors[0].Value.Length, vectors);
    }

    private void Add(IReadOnlyList<string> texts, GeneratedEmbeddings<Embedding<float>> generated)
    {
        lock (_gate)
        {
            for (var index = 0; index < texts.Count && index < generated.Count; index++)
            {
                _vectors[texts[index]] = generated[index].Vector.ToArray();
            }
        }
    }

    private sealed class Recording(IEmbeddingGenerator<string, Embedding<float>> inner, EmbeddingRecorder recorder) : IEmbeddingGenerator<string, Embedding<float>>
    {
        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            var texts = values.ToList();
            var generated = await inner.GenerateAsync(texts, options, cancellationToken).ConfigureAwait(false);
            recorder.Add(texts, generated);
            return generated;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

        public void Dispose() => inner.Dispose();
    }
}

/// <summary>
/// The models of a run, put in place of the host's: the answer model (for the feature the completions use) and the
/// embedding model, each as it is, recorded, or replayed (design 10 §7.1: recorded model sessions and embeddings).
/// </summary>
public sealed class EvaluationModels
{
    /// <summary>The feature the completion service counts its model calls against.</summary>
    public const string CompletionFeature = "chat.completion";

    /// <summary>The answer model; the extractive one offline.</summary>
    public Func<IChatClient, IChatClient> Answers { get; init; } = _ => new ExtractiveChatClient();

    /// <summary>The embedding model, given the host's; the host's own by default.</summary>
    public Func<IEmbeddingGenerator<string, Embedding<float>>, IEmbeddingGenerator<string, Embedding<float>>> Embeddings { get; init; } = generator => generator;

    /// <summary>How the models describe themselves, given the provider's description; a replay gives the recorded vectors' width.</summary>
    public Func<ModelDescriptor, ModelDescriptor> Describe { get; init; } = descriptor => descriptor;

    /// <summary>Replaces the host's model resolver with one that gives these models.</summary>
    public void Configure(WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var resolver = services.Last(descriptor => descriptor.ServiceType == typeof(IPlatformModelResolver));
        services.Remove(resolver);
        services.AddScoped<IPlatformModelResolver>(provider => new Resolver((IPlatformModelResolver)ActivatorUtilities.CreateInstance(provider, resolver.ImplementationType!), this));
        services.AddScoped<PrismRag.Abstractions.Models.IModelResolver>(provider => provider.GetRequiredService<IPlatformModelResolver>());
    }

    private sealed class Resolver(IPlatformModelResolver inner, EvaluationModels models) : IPlatformModelResolver
    {
        public async ValueTask<IChatClient> GetChatClientAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(use);
            var client = await inner.GetChatClientAsync(model, use, cancellationToken).ConfigureAwait(false);
            return use.Feature == CompletionFeature ? models.Answers(client) : client;
        }

        public async ValueTask<IEmbeddingGenerator<string, Embedding<float>>> GetEmbeddingGeneratorAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) =>
            models.Embeddings(await inner.GetEmbeddingGeneratorAsync(model, use, cancellationToken).ConfigureAwait(false));

        public async ValueTask<ModelDescriptor> DescribeAsync(ModelRef model, CancellationToken cancellationToken = default) =>
            models.Describe(await inner.DescribeAsync(model, cancellationToken).ConfigureAwait(false));

        public IPlatformModelResolver InWorkspace(WorkspaceId owningWorkspace) => new Resolver(inner.InWorkspace(owningWorkspace), models);

        public ValueTask<IReranker> GetRerankerAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetRerankerAsync(model, use, cancellationToken);

        public ValueTask<ISpeechToText> GetSpeechToTextAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetSpeechToTextAsync(model, use, cancellationToken);

        public ValueTask<ITextToSpeech> GetTextToSpeechAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetTextToSpeechAsync(model, use, cancellationToken);

        public ValueTask<IDocumentOcr> GetDocumentOcrAsync(ModelRef? model, ModelUse use, CancellationToken cancellationToken = default) => inner.GetDocumentOcrAsync(model, use, cancellationToken);

        public ValueTask<ModelRef> ResolveDefaultAsync(ModelCapabilities capability, CancellationToken cancellationToken = default) => inner.ResolveDefaultAsync(capability, cancellationToken);
    }
}

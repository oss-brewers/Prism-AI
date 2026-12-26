using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Api;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Models.Application;

/// <summary>
/// The playground (FR-MOD-018): a test prompt or embedding to a model of the workspace, through the resolver, so that
/// it is metered, traced and held to the instance's limits like any other use, under the feature <c>playground</c>.
/// </summary>
internal sealed class ModelPlayground(IPlatformModelResolver resolver, TimeProvider timeProvider)
{
    /// <summary>The feature the playground's use is metered under.</summary>
    public const string Feature = "playground";

    /// <summary>The most texts one embedding request may hold.</summary>
    public const int MaxInputs = 16;

    /// <summary>The most documents one rerank request may hold.</summary>
    public const int MaxDocuments = 50;

    private static readonly ModelUse _use = new(Feature);

    /// <summary>
    /// Asks the model and streams its answer as server-sent events. A failure before the first update (an unknown model,
    /// a provider that is down) is answered as a problem document; one after it as an <c>error</c> event.
    /// </summary>
    public async Task<IResult> ChatAsync(PlaygroundChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var parsed = ModelRef.TryParse(request.Model, out var reference);
        if (!parsed)
        {
            failures.Add(new("model", "Write the model as model@instance@provider, such as gpt-4o@main@openai."));
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            failures.Add(new("prompt", "Write a prompt."));
        }

        if (request.MaxOutputTokens is <= 0)
        {
            failures.Add(new("maxOutputTokens", "The most tokens of the answer is at least 1."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, parsed ? ValidationError.DefaultCode : ModelsErrorCodes.ReferenceInvalid).ToProblem();
        }

        var started = timeProvider.GetTimestamp();
        IChatClient client;
        try
        {
            client = await resolver.GetChatClientAsync(reference, _use, cancellationToken).ConfigureAwait(false);
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error.ToProblem();
        }

        List<ChatMessage> messages = request.System is { Length: > 0 } system
            ? [new(ChatRole.System, system), new(ChatRole.User, request.Prompt)]
            : [new(ChatRole.User, request.Prompt)];
        var options = new ChatOptions { MaxOutputTokens = request.MaxOutputTokens, Temperature = request.Temperature };
        var updates = client.GetStreamingResponseAsync(messages, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
        bool first;
        try
        {
            first = await updates.MoveNextAsync().ConfigureAwait(false);
        }
        catch (PortException failure)
        {
            await updates.DisposeAsync().ConfigureAwait(false);
            client.Dispose();
            return ModelErrors.From(failure).ToProblem();
        }

        return TypedResults.ServerSentEvents(StreamAsync(client, updates, first, started, cancellationToken));
    }

    /// <summary>Embeds the texts and answers their vectors and usage.</summary>
    public async Task<IResult> EmbedAsync(PlaygroundEmbedRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var parsed = ModelRef.TryParse(request.Model, out var reference);
        if (!parsed)
        {
            failures.Add(new("model", "Write the model as model@instance@provider, such as text-embedding-3-small@main@openai."));
        }

        if (request.Inputs is not { Count: > 0 and <= MaxInputs } inputs || inputs.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add(new("inputs", $"Give one to {MaxInputs} texts, none of them empty."));
        }

        if (request.Dimensions is <= 0)
        {
            failures.Add(new("dimensions", "The dimensions are at least 1."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, parsed ? ValidationError.DefaultCode : ModelsErrorCodes.ReferenceInvalid).ToProblem();
        }

        var started = timeProvider.GetTimestamp();
        try
        {
            using var generator = await resolver.GetEmbeddingGeneratorAsync(reference, _use, cancellationToken).ConfigureAwait(false);
            var embeddings = await generator.GenerateAsync(request.Inputs, new EmbeddingGenerationOptions { Dimensions = request.Dimensions }, cancellationToken).ConfigureAwait(false);
            var vectors = embeddings.Select(embedding => (IReadOnlyList<float>)embedding.Vector.ToArray()).ToList();
            var usage = new PlaygroundUsage(embeddings.Usage?.InputTokenCount ?? 0, 0, timeProvider.GetElapsedTime(started).TotalMilliseconds);
            return TypedResults.Ok(new PlaygroundEmbedResponse(reference.ToString(), vectors.Count > 0 ? vectors[0].Count : 0, vectors, usage));
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error.ToProblem();
        }
        catch (PortException failure)
        {
            return ModelErrors.From(failure).ToProblem();
        }
    }

    /// <summary>Ranks the documents against the query and answers them best first, with the time the call took.</summary>
    public async Task<IResult> RerankAsync(PlaygroundRerankRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var parsed = ModelRef.TryParse(request.Model, out var reference);
        if (!parsed)
        {
            failures.Add(new("model", "Write the model as model@instance@provider, such as rerank-v3@main@rerank-http."));
        }

        if (string.IsNullOrWhiteSpace(request.Query))
        {
            failures.Add(new("query", "Write a query."));
        }

        if (request.Documents is not { Count: > 0 and <= MaxDocuments } documents || documents.Any(string.IsNullOrWhiteSpace))
        {
            failures.Add(new("documents", $"Give one to {MaxDocuments} documents, none of them empty."));
        }

        if (request.TopN is <= 0)
        {
            failures.Add(new("topN", "Ask for at least one document."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, parsed ? ValidationError.DefaultCode : ModelsErrorCodes.ReferenceInvalid).ToProblem();
        }

        var started = timeProvider.GetTimestamp();
        try
        {
            var reranker = await resolver.GetRerankerAsync(reference, _use, cancellationToken).ConfigureAwait(false);
            var scores = await reranker.RerankAsync(request.Query, request.Documents, new RerankOptions { TopN = request.TopN }, cancellationToken).ConfigureAwait(false);
            var results = scores.OrderByDescending(score => score.Score).Select(score => new PlaygroundRerankScore(score.Index, request.Documents[score.Index], score.Score)).ToList();
            return TypedResults.Ok(new PlaygroundRerankResponse(reference.ToString(), results, new PlaygroundUsage(0, 0, timeProvider.GetElapsedTime(started).TotalMilliseconds)));
        }
        catch (ModelResolutionException failure)
        {
            return failure.Error.ToProblem();
        }
        catch (PortException failure)
        {
            return ModelErrors.From(failure).ToProblem();
        }
    }

    private static string FinishReasonOf(ChatFinishReason? reason) => reason?.Value ?? "stop";

    private async IAsyncEnumerable<SseItem<PlaygroundChatEvent>> StreamAsync(
        IChatClient client,
        IAsyncEnumerator<ChatResponseUpdate> updates,
        bool more,
        long started,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var owned = client;
        await using var reading = updates.ConfigureAwait(false);
        ChatFinishReason? finish = null;
        UsageDetails? usage = null;
        Error? failed = null;
        var sequence = 0;
        SseItem<PlaygroundChatEvent> Next(string name, PlaygroundChatEvent data) =>
            new(data, name) { EventId = (++sequence).ToString(CultureInfo.InvariantCulture) };
        while (more)
        {
            var update = updates.Current;
            finish = update.FinishReason ?? finish;
            foreach (var content in update.Contents)
            {
                switch (content)
                {
                    case TextReasoningContent { Text.Length: > 0 } reasoning:
                        yield return Next(PlaygroundEvents.Reasoning, new PlaygroundChatEvent(Text: reasoning.Text));
                        break;
                    case TextContent { Text.Length: > 0 } text:
                        yield return Next(PlaygroundEvents.Delta, new PlaygroundChatEvent(Text: text.Text));
                        break;
                    case UsageContent reported:
                        usage = reported.Details;
                        break;
                }
            }

            try
            {
                more = await updates.MoveNextAsync().ConfigureAwait(false);
            }
            catch (PortException failure)
            {
                failed = ModelErrors.From(failure);
                more = false;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (failed is not null)
        {
            yield return Next(PlaygroundEvents.Error, new PlaygroundChatEvent(Code: failed.Code, Detail: failed.Message));
            yield break;
        }

        yield return Next(PlaygroundEvents.Usage, new PlaygroundChatEvent(Usage: new PlaygroundUsage(usage?.InputTokenCount ?? 0, usage?.OutputTokenCount ?? 0, timeProvider.GetElapsedTime(started).TotalMilliseconds)));
        yield return Next(PlaygroundEvents.Completed, new PlaygroundChatEvent(FinishReason: FinishReasonOf(finish)));
    }
}

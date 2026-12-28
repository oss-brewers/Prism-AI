using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Infrastructure.Api;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Endpoints;

/// <summary>
/// Answers and citations as routes (L10, section 4; C5.2). <c>POST /answers</c> streams an answer's events as server-sent
/// events, or folds them into one response with <c>stream: false</c>; nothing of an answer is stored.
/// <c>POST /citations:attribute</c> attributes a caller's text to the passages it names by handle, read under the caller's
/// access, or to text the caller supplies.
/// </summary>
internal sealed class AnswerEndpointModule : IEndpointModule
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var answers = endpoints.MapApiGroup("answers", "Answers").Protected();
        answers.MapPost("/", AnswerAsync).WithName("Answer").WithSummary("A cited answer to a question, streamed as server-sent events or given whole; nothing of it is stored.")
            .Produces<AnswerResponse>().ProducesAlternate<RouteHandlerBuilder, AnswerResponse>(StatusCodes.Status200OK, "text/event-stream")
            .RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope).InClass(EndpointClass.Inference);
        var actions = endpoints.MapGroup("/rag/v1").WithTags("Answers").Protected();
        actions.MapPost("/citations:attribute", AttributeAsync).WithName("AttributeCitations").WithSummary("Attributes a text's markers, and its uncited sentences by similarity, to passages named by handle or supplied as text.")
            .Produces<CitedAnswer>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope).InClass(EndpointClass.Inference);
    }

    /// <summary>The answer request of a route request.</summary>
    internal static AnswerRequest ToAnswer(AnswerHttpRequest request) => new(new RetrievalRequest(request.Question, request.Datasets ?? [])
    {
        Template = request.Template,
        Strategy = request.Strategy,
        Documents = request.Documents,
        History = request.History,
        Settings = request.Settings ?? RetrievalSettings.Default,
    })
    {
        Stream = request.Stream,
        Overrides = request.Answer,
    };

    private static async Task<IResult> AnswerAsync(AnswerHttpRequest request, IAnswerService answers, HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Question))
        {
            return Error.Validation(RetrievalErrors.Invalid, "question: an answer needs a question.").ToProblem();
        }

        var events = answers.AnswerAsync(ToAnswer(request), context.RequestAborted);
        if (request.Stream)
        {
            // The stream goes out as it is written: no layer may hold it back.
            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await EventStreams.WriteAsync(context, WireAsync(events, context.RequestAborted), null, context.RequestAborted).ConfigureAwait(false);
            return Results.Empty;
        }

        string? strategy = null;
        var reasoning = new StringBuilder();
        AnswerUsage? usage = null;
        await foreach (var item in events.ConfigureAwait(false))
        {
            switch (item)
            {
                case AnswerFailed failed:
                    return failed.Error.ToProblem();
                case AnswerRetrievalCompleted retrieved:
                    strategy = retrieved.Strategy;
                    break;
                case AnswerReasoningDelta thought:
                    reasoning.Append(thought.Text);
                    break;
                case AnswerUsage used:
                    usage = used;
                    break;
                case AnswerCompleted completed:
                    return Results.Ok(new AnswerResponse(completed.Text, completed.Citations, completed.Sources, completed.Completeness, completed.FinishReason, usage)
                    {
                        Strategy = strategy ?? "hybrid",
                        Reasoning = reasoning.Length > 0 ? reasoning.ToString() : null,
                        Unsupported = completed.Unsupported,
                    });
            }
        }

        return Error.Unexpected("answer.incomplete", "The answer ended without completing.").ToProblem();
    }

    /// <summary>An answer's events as they go on the wire (L10, section 4).</summary>
    internal static async IAsyncEnumerable<ServerSentEvent> WireAsync(IAsyncEnumerable<AnswerEvent> events, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in events.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var id = item.Sequence.ToString(CultureInfo.InvariantCulture);
            (string Name, object Data)? wire = item switch
            {
                AnswerRetrievalCompleted retrieved => ("retrieval.completed", new { strategy = retrieved.Strategy, completeness = retrieved.Completeness, identity = retrieved.Identity, found = retrieved.Found, included = retrieved.Included, sources = retrieved.Sources }),
                AnswerContentDelta delta => ("content.delta", new { text = delta.Text }),
                AnswerReasoningDelta thought => ("reasoning.delta", new { text = thought.Text }),
                AnswerCitations cited => ("citations", new { citations = cited.Answer.Citations }),
                AnswerRevised revised => ("answer.revised", new { text = revised.Text, citations = revised.Citations, removed = revised.Removed }),
                AnswerUsage used => ("usage", new { inputTokens = used.InputTokens, outputTokens = used.OutputTokens }),
                AnswerCompleted completed => ("answer.completed", new { text = completed.Text, citations = completed.Citations, sources = completed.Sources, unsupported = completed.Unsupported, completeness = completed.Completeness, finishReason = completed.FinishReason }),
                AnswerFailed failed => ("error", ProblemMapping.ToProblemDetails(failed.Error)),
                _ => null,
            };
            if (wire is { } named)
            {
                yield return new ServerSentEvent(id, named.Name, JsonSerializer.Serialize(named.Data, _json));
            }
        }
    }

    private static async Task<IResult> AttributeAsync(AttributionRequest request, IPassageRefs refs, IChunkReader reader, ICitationService citations, HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Text) || request.Sources is null)
        {
            return Error.Validation(RetrievalErrors.Invalid, "text: a text to attribute, with its sources.").ToProblem();
        }

        var sources = new List<SuppliedSource>();
        foreach (var source in request.Sources)
        {
            if (source.Ref is { } handle)
            {
                var passage = refs.Resolve(handle);
                if (passage.IsFailure)
                {
                    return passage.Error.ToProblem();
                }

                var listed = await reader.ListAsync(new ChunkScope([passage.Value.Dataset]), passage.Value.Document, [passage.Value.ChunkId], 0, context.RequestAborted).ConfigureAwait(false);
                var hit = listed.IsSuccess ? listed.Value.Chunks.FirstOrDefault(chunk => chunk.Chunk.Id == passage.Value.ChunkId) : null;
                if (hit is null)
                {
                    return (listed.IsFailure ? listed.Error : Error.NotFound(RetrievalErrors.DocumentNotFound, "A passage named does not exist, or you cannot read it.")).ToProblem();
                }

                sources.Add(new SuppliedSource(source.Id, hit.Chunk.Text)
                {
                    ChunkId = hit.Chunk.Id,
                    Document = hit.Chunk.Document,
                    DocumentName = hit.Chunk.DocumentName,
                    Dataset = hit.Chunk.Dataset,
                    Pages = hit.Chunk.Pages,
                    Positions = hit.Chunk.Positions,
                    SourceUrl = hit.Chunk.SourceUrl,
                });
            }
            else if (source.Text is { Length: > 0 } text)
            {
                sources.Add(new SuppliedSource(source.Id, text) { Kind = "supplied" });
            }
            else
            {
                return Error.Validation(RetrievalErrors.Invalid, $"sources: the source {source.Id} gives neither a ref nor a text.").ToProblem();
            }
        }

        var cited = await citations.AttributeAsync(request.Text, sources, new CitationOptions { Similarity = request.Attribute }, context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(cited);
    }
}

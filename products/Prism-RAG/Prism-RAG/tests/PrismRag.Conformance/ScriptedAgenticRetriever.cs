using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;

namespace PrismRag.Conformance;

/// <summary>
/// A host's agentic retriever for hosts and tests (C5.7): it answers every request with the passages and the answer it was
/// given, or with the error, and records what it was asked, so that a test sees the scope, the effort level and the deadline
/// that reached it.
/// </summary>
/// <param name="read">The passages it answers with.</param>
/// <param name="answer">The answer it gives when one is wanted; none when null.</param>
/// <param name="error">The error it answers with instead, when one is given.</param>
public sealed class ScriptedAgenticRetriever(IReadOnlyList<RankedChunk> read, string? answer = null, Error? error = null) : IAgenticRetriever
{
    /// <summary>The requests it was given, in order.</summary>
    public System.Collections.ObjectModel.Collection<AgenticRequest> Requests { get; } = [];

    /// <summary>The completeness it answers with.</summary>
    public Completeness Completeness { get; init; } = Completeness.Complete;

    /// <inheritdoc />
    public Task<Result<AgenticResult>> RetrieveAsync(AgenticRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (Requests)
        {
            Requests.Add(request);
        }

        return Task.FromResult(error is not null
            ? Result.Failure<AgenticResult>(error)
            : Result.Success(new AgenticResult(read, request.WantAnswer ? answer : null, Completeness, new RetrievalTrace(request.Question, [new RetrievalTraceStep("agent", 0, 1, read.Count, [$"effort {request.Effort}"])]))));
    }
}

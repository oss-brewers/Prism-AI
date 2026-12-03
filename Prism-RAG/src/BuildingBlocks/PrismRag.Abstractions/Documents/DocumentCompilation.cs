using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Documents;

/// <summary>The compilation of one document that the ingestion pipeline's Compiler stage asks for (design document 05, section 13.1).</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Dataset">The dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="DocumentName">Its name.</param>
/// <param name="Generation">The index generation the stage writes, which the extra records join.</param>
/// <param name="TemplateGroup">The template group the stage names (design document 05, section 13).</param>
/// <param name="Chunks">The document's chunks, in reading order.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentCompilationRequest(WorkspaceId Workspace, DatasetId Dataset, DocumentId Document, string DocumentName, int Generation, Guid TemplateGroup, IReadOnlyList<Chunk> Chunks)
{
    /// <summary>The chat model the compilers call, <c>model@instance@provider</c>; the workspace's default when not given.</summary>
    public string? ChatModel { get; init; }
}

/// <summary>What the compilation of a document gave.</summary>
/// <param name="Records">Records to index with the document's chunks in the same generation: summaries, tree nodes, claims.</param>
/// <param name="ArtifactsWritten">How many artifacts were created or replaced.</param>
/// <param name="Warnings">What could not be done fully.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentCompilationOutcome(IReadOnlyList<Chunk> Records, int ArtifactsWritten, IReadOnlyList<StageWarning> Warnings);

/// <summary>
/// The document scope of compilation (FR-KC-020), which the Compilation module provides and the ingestion pipeline calls
/// without depending on it: the Compiler stage of an ingestion run hands it a document's chunks; the
/// document-scope templates of the group are compiled at once, their artifacts stored and their records handed back, and
/// the dataset-scope templates are queued for the background scheduler, so that the document never waits for them.
/// </summary>
public interface IDocumentCompilation
{
    /// <summary>Compiles a document's chunks with a template group.</summary>
    Task<Result<DocumentCompilationOutcome>> CompileAsync(DocumentCompilationRequest request, CancellationToken cancellationToken);
}

/// <summary>The records a compiled artifact adds to the index, named in its <see cref="CompiledArtifact.Fields"/> under <see cref="Field"/>.</summary>
public static class CompiledRecords
{
    /// <summary>The field of an artifact that names the kind of record it adds: <c>summary</c>, <c>tree_node</c> or <c>claim</c>.</summary>
    public const string Field = "record";
}

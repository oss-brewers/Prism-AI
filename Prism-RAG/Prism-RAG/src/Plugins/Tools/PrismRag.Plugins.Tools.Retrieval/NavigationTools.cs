using System.Globalization;
using System.Text;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.AI.Agents;
using PrismRag.Retrieval.Contracts;

namespace PrismRag.Plugins.Tools.Retrieval;

/// <summary>
/// The navigation tools of the agentic retrieval (design document 06, section 14.1), over the compiled artifacts:
/// <c>navigate_tree</c> routes a question to the documents whose compiled structure matches, each with a short outline;
/// <c>navigate_structure</c> gives a document's outline and its claims that match, each claim's chunk registered with the
/// run's citations and shown by its <c>ref</c>. They are offered only when the datasets have artifacts, and only on a
/// platform with the Compilation module.
/// </summary>
/// <param name="reader">The reads of chunks, by which a claim's chunk is registered.</param>
/// <param name="navigation">The reads of compiled artifacts; none without the Compilation module.</param>
public sealed class NavigationTools(IChunkReader reader, IEnumerable<INavigationService> navigation) : IAgenticNavigationTools
{
    /// <summary>The name of the routing tool.</summary>
    public const string Tree = "navigate_tree";

    /// <summary>The name of the outline tool.</summary>
    public const string Structure = "navigate_structure";

    /// <summary>The most documents a routing gives.</summary>
    public const int RouteLimit = 5;

    private const string TreeSchema = """
        {"type":"object","properties":{"query":{"type":"string","description":"What to look for, in a few words"}},"required":["query"],"additionalProperties":false}
        """;

    private const string StructureSchema = """
        {"type":"object","properties":{"doc_id":{"type":"string","description":"The document's handle, such as d1"},"query":{"type":"string","description":"What to look for in it; leave it out for the whole outline"}},"required":["doc_id"],"additionalProperties":false}
        """;

    /// <inheritdoc />
    public IReadOnlyList<AITool> Create(AgenticToolsetRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (navigation.FirstOrDefault() is not { } service)
        {
            return [];
        }

        return
        [
            new SchemaFunction(Tree, "Finds the documents whose compiled outline or summaries match what you look for, with a short outline of each. Use it to decide which documents to read.", TreeSchema,
                (arguments, token) => RouteAsync(service, request, ToolArguments.Text(arguments, "query"), token)),
            new SchemaFunction(Structure, "Shows a document's outline with page ranges, and its claims that match what you look for, each with the words it rests on and a ref to cite.", StructureSchema,
                (arguments, token) => StructureAsync(service, request, ToolArguments.Text(arguments, "doc_id"), ToolArguments.Text(arguments, "query"), token)),
        ];
    }

    private async Task<string> RouteAsync(INavigationService service, AgenticToolsetRequest request, string? query, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Give a query.";
        }

        var routed = await service.RouteAsync(request.Datasets, query, RouteLimit, cancellationToken).ConfigureAwait(false);
        routed = [.. routed.Where(found => request.Documents is null || request.Documents.Contains(found.Document))];

        // A compiled outline of a document the caller's access lists keep from them is not shown (FR-CON-011).
        var visible = new List<NavigatedDocument>(routed.Count);
        foreach (var found in routed)
        {
            if (await VisibleAsync(request, found.Document, cancellationToken).ConfigureAwait(false))
            {
                visible.Add(found);
            }
        }

        routed = visible;
        if (routed.Count == 0)
        {
            return "No document's outline matches.";
        }

        var text = new StringBuilder();
        foreach (var found in routed)
        {
            text.Append(CultureInfo.InvariantCulture, $"[{request.Handles.Of(found.Document, found.Title)}] {found.Title}");
            if (found.Outline.Count > 0)
            {
                text.Append(" — ").AppendJoin("; ", found.Outline);
            }

            text.Append('\n');
        }

        return text.ToString().TrimEnd();
    }

    // Whether the caller may read the document: the chunk reader finds it only then.
    private async Task<bool> VisibleAsync(AgenticToolsetRequest request, PrismRag.SharedKernel.Ids.DocumentId document, CancellationToken cancellationToken) =>
        (await reader.ListAsync(new ChunkScope(request.Datasets) { Documents = [document] }, document, [], 0, cancellationToken).ConfigureAwait(false)).IsSuccess;

    private async Task<string> StructureAsync(INavigationService service, AgenticToolsetRequest request, string? handle, string? query, CancellationToken cancellationToken)
    {
        if (request.Handles.Find(handle) is not { } document || (request.Documents is { } allowed && !allowed.Contains(document))
            || !await VisibleAsync(request, document, cancellationToken).ConfigureAwait(false))
        {
            return $"There is no document {handle} to read; use a handle such as d1 that a search gave.";
        }

        if (await service.StructureAsync(request.Datasets, document, query, cancellationToken).ConfigureAwait(false) is not { } structure)
        {
            return "The document has no compiled outline.";
        }

        var text = new StringBuilder("Outline:\n");
        foreach (var section in structure.Outline)
        {
            text.Append(' ', section.Level * 2).Append("- ").Append(section.Title);
            if (section.Pages is { } pages)
            {
                text.Append(CultureInfo.InvariantCulture, $" (p. {pages})");
            }

            text.Append('\n');
        }

        if (structure.Claims.Count == 0)
        {
            return text.Append(query is null ? "No claims." : "No claim matches.").ToString();
        }

        // Each claim's chunk is registered with the run's citations, so that the model cites it by its ref.
        var listed = await reader.ListAsync(new ChunkScope(request.Datasets), document, [.. structure.Claims.Select(claim => claim.ChunkId).Distinct(StringComparer.Ordinal)], 0, cancellationToken).ConfigureAwait(false);
        var refs = new Dictionary<string, int>(StringComparer.Ordinal);
        if (listed.IsSuccess)
        {
            var registered = request.Sources.Add([.. listed.Value.Chunks.Select(hit => hit.Chunk)]);
            foreach (var source in registered.Where(source => source.ChunkId is not null))
            {
                refs[source.ChunkId!] = source.Id;
            }
        }

        text.Append("Claims:\n");
        foreach (var claim in structure.Claims.Where(claim => refs.ContainsKey(claim.ChunkId)))
        {
            text.Append(CultureInfo.InvariantCulture, $"{claim.Statement} | Evidence: \"{claim.Quote}\" [{request.Handles.Of(document)}] ref={refs[claim.ChunkId]}\n");
        }

        return text.ToString().TrimEnd();
    }
}

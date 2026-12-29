using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Infrastructure.Api;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Endpoints;

/// <summary>
/// The retrieval toolset as routes (L10, section 5; C5.7): <c>POST /tools/&lt;name&gt;</c>, so that any agent can do agentic
/// retrieval itself. Each runs under the caller's principal over datasets the caller may read (one it may not is answered
/// as one that does not exist), with the access lists applied by the reader, and gives each passage its signed handle. A
/// tool the store or the compiled knowledge cannot serve answers <c>tool.unavailable</c>.
/// </summary>
internal sealed class ToolEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var tools = endpoints.MapApiGroup("tools", "Tools").Protected();
        tools.MapPost("/grep-chunks", GrepAsync).WithName("ToolGrepChunks").WithSummary("The chunks whose text matches a regular expression, in reading order.")
            .Produces<ToolPassages>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/search-keyword-chunks", KeywordAsync).WithName("ToolSearchKeywordChunks").WithSummary("Up to five queries by keyword, merged by best relevance.")
            .Produces<ToolPassages>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/search-semantic-chunks", SemanticAsync).WithName("ToolSearchSemanticChunks").WithSummary("Up to five queries by meaning, merged by best relevance.")
            .Produces<ToolPassages>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/read-chunks", ReadAsync).WithName("ToolReadChunks").WithSummary("Named chunks of one document with their neighbours, in reading order.")
            .Produces<ToolPassages>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/search-metadata", MetadataAsync).WithName("ToolSearchMetadata").WithSummary("The documents whose metadata meets conditions.")
            .Produces<ToolDocuments>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/navigate-tree", NavigateAsync).WithName("ToolNavigateTree").WithSummary("The documents whose compiled structure matches a query, with a short outline.")
            .Produces<ToolNavigation>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/navigate-structure", StructureAsync).WithName("ToolNavigateStructure").WithSummary("A document's outline and its claims that match a query.")
            .Produces<ToolStructure>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
        tools.MapPost("/graph-neighbours", GraphAsync).WithName("ToolGraphNeighbours").WithSummary("The entities a query names, with their relations and the source chunks of each.")
            .Produces<GraphContext>().RequirePermission(Permission.Read, RetrievalEndpointModule.ReadScope);
    }

    private static async Task<IResult> GrepAsync(GrepToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, request.Documents, context.RequestAborted).ConfigureAwait(false);
        return scope.IsFailure ? scope.Error.ToProblem() : caller.Passages(await tools.GrepAsync(scope.Value, request.Pattern, context.RequestAborted).ConfigureAwait(false), snippet: true);
    }

    private static async Task<IResult> KeywordAsync(SearchToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, request.Documents, context.RequestAborted).ConfigureAwait(false);
        return scope.IsFailure ? scope.Error.ToProblem() : caller.Passages(await tools.SearchKeywordAsync(scope.Value, request.Queries, context.RequestAborted).ConfigureAwait(false), snippet: true, scored: true);
    }

    private static async Task<IResult> SemanticAsync(SearchToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, request.Documents, context.RequestAborted).ConfigureAwait(false);
        return scope.IsFailure ? scope.Error.ToProblem() : caller.Passages(await tools.SearchSemanticAsync(scope.Value, request.Queries, context.RequestAborted).ConfigureAwait(false), snippet: true, scored: true);
    }

    private static async Task<IResult> ReadAsync(ReadChunksToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, [request.Document], context.RequestAborted).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error.ToProblem();
        }

        var listing = await tools.ReadChunksAsync(scope.Value, request.Document, request.Chunks ?? [], request.Neighbours, context.RequestAborted).ConfigureAwait(false);
        return listing.IsFailure
            ? ToolCaller.Refusal(listing.Error).ToProblem()
            : Results.Ok(new ToolPassages([.. listing.Value.Chunks.Select(hit => caller.Passage(hit.Chunk) with { Ordinal = hit.Ordinal, Text = hit.Chunk.Text })]) { DocumentChunksTotal = listing.Value.Total });
    }

    private static async Task<IResult> MetadataAsync(MetadataToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, request.Documents, context.RequestAborted).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error.ToProblem();
        }

        var found = await tools.SearchMetadataAsync(scope.Value, request.Conditions ?? [], request.Logic, context.RequestAborted).ConfigureAwait(false);
        return found.IsFailure ? ToolCaller.Refusal(found.Error).ToProblem() : Results.Ok(new ToolDocuments(found.Value));
    }

    private static async Task<IResult> NavigateAsync(NavigateToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, request.Documents, context.RequestAborted).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error.ToProblem();
        }

        var found = await tools.NavigateTreeAsync(scope.Value, request.Query, context.RequestAborted).ConfigureAwait(false);
        return found.IsFailure ? ToolCaller.Refusal(found.Error).ToProblem() : Results.Ok(new ToolNavigation(found.Value));
    }

    private static async Task<IResult> StructureAsync(StructureToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, [request.Document], context.RequestAborted).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error.ToProblem();
        }

        var found = await tools.NavigateStructureAsync(scope.Value, request.Document, request.Query, context.RequestAborted).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return ToolCaller.Refusal(found.Error).ToProblem();
        }

        if (found.Value is not { } structure)
        {
            return Error.Conflict(ToolErrors.Unavailable, "The document has no compiled structure to navigate.").ToProblem();
        }

        return Results.Ok(new ToolStructure(structure.Outline, [.. structure.Claims.Select(claim => new ToolClaim(claim.Statement, claim.Quote, claim.ChunkId, caller.Ref(structure.Dataset, structure.Document, claim.ChunkId)))]));
    }

    private static async Task<IResult> GraphAsync(GraphToolRequest request, IRetrievalToolset tools, ToolCaller caller, HttpContext context)
    {
        var scope = await caller.ScopeAsync(request.Datasets, null, context.RequestAborted).ConfigureAwait(false);
        if (scope.IsFailure)
        {
            return scope.Error.ToProblem();
        }

        var found = await tools.GraphNeighboursAsync(scope.Value, request.Entity, request.Depth, context.RequestAborted).ConfigureAwait(false);
        return found.IsFailure ? ToolCaller.Refusal(found.Error).ToProblem() : Results.Ok(found.Value);
    }
}

/// <summary>What the tool routes and the MCP tools share: the scope after the read rule, and the passages' handles.</summary>
internal sealed class ToolCaller(IDatasetCatalog catalog, IKnowledgeContext caller, IPassageRefs? refs = null)
{
    /// <summary>The scope of the datasets named, each one the caller may read; one that is not is answered as not found.</summary>
    public async Task<Result<ChunkScope>> ScopeAsync(IReadOnlyList<DatasetId>? datasets, IReadOnlyList<DocumentId>? documents, CancellationToken cancellationToken)
    {
        if (datasets is not { Count: > 0 })
        {
            return Error.Validation(RetrievalErrors.Invalid, "datasets: name at least one dataset.");
        }

        var named = datasets.Distinct().ToList();
        var readable = await catalog.ReadableAsync(named, cancellationToken).ConfigureAwait(false);
        return readable.Count == named.Count
            ? new ChunkScope(named) { Documents = documents is { Count: > 0 } ? documents : null }
            : Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset does not exist, or you may not read it.");
    }

    /// <summary>A passage handle, when handles are issued in this host.</summary>
    public string? Ref(DatasetId dataset, DocumentId document, string chunkId) =>
        refs is not null && caller.Current is { } tenant && !dataset.IsEmpty ? refs.Issue(new PassageRef(tenant, dataset, document, chunkId)) : null;

    /// <summary>A ranked chunk as a tool's passage.</summary>
    public ToolPassage Passage(RankedChunk chunk) =>
        new(Ref(chunk.Dataset, chunk.Document, chunk.Id), chunk.Id, chunk.Document, chunk.DocumentName, chunk.Dataset, chunk.Pages);

    /// <summary>A search's hits as the route's answer.</summary>
    public IResult Passages(Result<IReadOnlyList<ChunkHit>> hits, bool snippet = false, bool scored = false) =>
        hits.IsFailure
            ? Refusal(hits.Error).ToProblem()
            : Results.Ok(new ToolPassages([.. hits.Value.Select(hit => Passage(hit.Chunk) with { Ordinal = hit.Ordinal, Snippet = snippet ? hit.Snippet : null, Score = scored ? Math.Round(hit.Chunk.Relevance, 4) : null })]));

    /// <summary>The toolset's refusal as the routes give it: a mode or navigation that is not there is <c>tool.unavailable</c>.</summary>
    public static Error Refusal(Error error) =>
        error.Code is RetrievalToolErrors.ModeUnavailable or RetrievalToolErrors.NavigationUnavailable ? Error.Conflict(ToolErrors.Unavailable, error.Message) : error;
}

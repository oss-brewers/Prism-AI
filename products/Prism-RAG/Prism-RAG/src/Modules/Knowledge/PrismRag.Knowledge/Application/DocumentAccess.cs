using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The documents a caller may read by their access lists (FR-CON-011; design document 07, section 3.3): every document of
/// a dataset for its owner and for the workspace's owners and admins; for anyone else, the documents without a list and
/// those whose list holds the caller or a group of theirs. The routes of one document answer 404 for a document the caller
/// may not read, as for one that does not exist, and the list of a dataset's documents leaves it out.
/// </summary>
internal sealed class DocumentReadAccess(KnowledgeDbContext context, IAccessPrincipals principals) : IDocumentReadCheck
{
    /// <summary>The documents of the query the caller may read, which are all of a dataset's documents.</summary>
    public async Task<IQueryable<Document>> FilterAsync(IQueryable<Document> documents, DatasetId dataset, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var caller = await principals.CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (await SeesWholeAsync(caller, dataset, cancellationToken).ConfigureAwait(false))
        {
            return documents;
        }

        // Enumerable.Contains by name: under C# 14 an array's Contains binds to the span overload, which EF cannot translate.
        var mine = caller.Principals.ToArray();
        return documents.Where(document => document.AccessPrincipals == null || document.AccessPrincipals.Any(principal => Enumerable.Contains(mine, principal)));
    }

    public async ValueTask<bool> MayReadAsync(string documentId, CancellationToken cancellationToken)
    {
        if (!DocumentId.TryParse(documentId, out var id))
        {
            return true;
        }

        var found = await context.Documents.AsNoTracking().Where(document => document.Id == id).Select(document => new { document.DatasetId, document.AccessPrincipals })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        // A document the workspace does not hold is the route's to answer; an open one is everyone's who reads the dataset.
        if (found?.AccessPrincipals is not { } restricted)
        {
            return true;
        }

        var caller = await principals.CurrentAsync(cancellationToken).ConfigureAwait(false);
        return restricted.Intersect(caller.Principals, StringComparer.Ordinal).Any() || await SeesWholeAsync(caller, found.DatasetId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> SeesWholeAsync(CallerAccess caller, DatasetId dataset, CancellationToken cancellationToken) =>
        caller.SeesEveryDocument
        || (caller.User is { } user && await context.Datasets.AsNoTracking().AnyAsync(found => found.Id == dataset && found.OwnerUserId == user, cancellationToken).ConfigureAwait(false));
}

/// <summary>
/// Gives documents the access lists of their source items (FR-CON-011): maps the source's principals through the
/// directory, keeps the list on the document, and writes the platform principals onto every index record of the document
/// when who may read it changed, so that a permission change at the source takes effect without ingesting it again.
/// </summary>
internal sealed class DocumentAccessWriter(KnowledgeDbContext context, IPrincipalDirectory directory, ISearchIndexProvider search, TimeProvider clock)
{
    public async Task<Result<bool>> SetAsync(Dataset dataset, DocumentId documentId, IReadOnlyCollection<string> principals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(principals);
        var document = await context.Documents.FirstOrDefaultAsync(candidate => candidate.Id == documentId && candidate.DatasetId == dataset.Id, cancellationToken).ConfigureAwait(false);
        if (document is null)
        {
            return Documents.NotFound;
        }

        var changed = await ApplyAsync(document, principals, cancellationToken).ConfigureAwait(false);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (changed)
        {
            await PatchAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        }

        return changed;
    }

    /// <summary>Maps the principals and gives the document its list, unsaved; true when who may read it changed.</summary>
    public async Task<bool> ApplyAsync(Document document, IReadOnlyCollection<string> principals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(principals);
        var (emails, groups) = DocumentAcl.Names(principals);
        var found = emails.Count + groups.Count == 0 ? DirectoryMatches.None : await directory.FindAsync(emails, groups, cancellationToken).ConfigureAwait(false);
        return document.SetAccess(DocumentAcl.Map(principals, found), clock.GetUtcNow());
    }

    /// <summary>Every record of the document, of every generation, takes its principals; an open document's lose them.</summary>
    public async Task PatchAsync(Dataset dataset, Document document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentNullException.ThrowIfNull(document);
        if (document.ActiveGeneration == 0 && document.IndexingGeneration is null)
        {
            return;
        }

        var patch = document.AccessPrincipals is { } restricted
            ? new RecordPatch(new Dictionary<string, object?> { [IndexFields.AclPrincipals] = restricted })
            : new RecordPatch(remove: [IndexFields.AclPrincipals]);
        try
        {
            await search.GetIndex(CollectionName.Chunks(dataset.EmbeddingDimensions))
                .PatchAsync(new IndexScope(document.WorkspaceId, [dataset.Id]), Filter.Eq(IndexFields.DocumentId, document.Id.ToString()), patch, cancellationToken).ConfigureAwait(false);
        }
        catch (PermanentPortException)
        {
            // No collection of the dataset's width: nothing was indexed in it.
        }
    }
}

using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// The access filter of document access lists (FR-CON-011; design document 07, section 3.3) for the datasets of a read:
/// none for a caller who sees every document of them (the workspace's owners and admins, and the owner of every dataset
/// read); otherwise the filter that keeps the records without principals, those whose principals hold the caller or a group
/// of theirs, and every record of the datasets the caller owns. A caller who is no user, such as a public embed's
/// visitor, reads only the records without principals.
/// </summary>
internal sealed class DocumentAccessFilter(IAccessPrincipals principals)
{
    /// <summary>The filter for the caller over the datasets, or null when the caller sees every document of them.</summary>
    public async Task<Filter?> ForAsync(IReadOnlyList<SearchableDataset> datasets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasets);
        var caller = await principals.CurrentAsync(cancellationToken).ConfigureAwait(false);
        return Decide(caller, datasets);
    }

    /// <summary>The decision, apart from where the caller's access comes from.</summary>
    public static Filter? Decide(CallerAccess caller, IReadOnlyList<SearchableDataset> datasets)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(datasets);
        if (caller.SeesEveryDocument)
        {
            return null;
        }

        var owned = caller.User is { } user ? datasets.Where(dataset => dataset.Owner == user).Select(dataset => dataset.Id).ToList() : [];
        return datasets.Count > 0 && owned.Count == datasets.Count ? null : DocumentAccess.Filter(caller.Principals, owned);
    }
}

/// <summary>
/// Step 150 (design document 06, section 2; FR-CON-011): the access filter of document access lists, after the scope. It
/// joins the base filter, so that the store keeps the records the caller may not read out of both legs, of the relaxed
/// pass and of every refill; a store that cannot filter in its query has it applied to the candidates. Every entry point
/// of retrieval goes through it: chat, agents and their tools, the MCP server, search apps, the external retrieval API and
/// retrieval testing.
/// </summary>
internal sealed class AclFilterStep(DocumentAccessFilter access, ISearchIndexProvider search) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.Access;

    public int Order => 150;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (await access.ForAsync(run.Datasets, cancellationToken).ConfigureAwait(false) is { } filter)
        {
            run.AccessFilter = filter;
            if (search.Capabilities.HasFlag(SearchCapabilities.FilterPushdown))
            {
                context.Filter = context.Filter is { } scope ? Filter.And(scope, filter) : filter;
                run.Note("Document access lists were applied in the store.");
            }
            else
            {
                run.PostFilter = run.PostFilter is { } other ? Filter.And(other, filter) : filter;
                run.Note("The store cannot filter in its query; document access lists were applied to the candidates.");
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Step 690 (L07, section 4; C5.4, C5.6): a graph's entity and community records are left out of a search that does not name their kind, and
/// compiled records that rest on several documents, such as entities, carry their source documents: such a record is kept
/// only for a caller who may read every one of them, since a record's text cannot be cut to what they may read, which
/// navigation does instead. The check is made once for the request's candidates.
/// </summary>
internal sealed class CompiledAccessStep(IServiceProvider services) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.CompiledAccess;

    public int Order => 690;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        // The graph's own records, entities (C5.4) and communities (C5.6), come only to a search that names their kind.
        var named = run.Settings.Kinds ?? [];
        var hidden = new[] { CompiledRecords.Entity, CompiledRecords.Community }.Where(kind => !named.Contains(kind, StringComparer.Ordinal)).ToList();
        if (hidden.Count > 0)
        {
            var entities = context.Candidates.Where(hit => RecordFields.Text(hit.Record.Fields.GetValueOrDefault(IndexFields.Kind)) is { } kind && hidden.Contains(kind, StringComparer.Ordinal)).ToHashSet();
            if (entities.Count > 0)
            {
                var others = context.Candidates.Where(hit => !entities.Contains(hit)).ToList();
                context.Candidates.Clear();
                foreach (var hit in others)
                {
                    context.Candidates.Add(hit);
                }
            }
        }

        var resting = context.Candidates.Select(hit => (Hit: hit, Sources: Sources(hit.Record))).Where(entry => entry.Sources.Count > 0).ToList();
        if (resting.Count > 0 && services.GetService(typeof(IDocumentAccessDirectory)) is IDocumentAccessDirectory access)
        {
            var unreadable = await access.UnreadableAsync([.. resting.SelectMany(entry => entry.Sources).Distinct()], cancellationToken).ConfigureAwait(false);
            if (unreadable.Count > 0)
            {
                var dropped = resting.Where(entry => entry.Sources.Any(unreadable.Contains)).Select(entry => entry.Hit).ToHashSet();
                var kept = context.Candidates.Where(hit => !dropped.Contains(hit)).ToList();
                context.Candidates.Clear();
                foreach (var hit in kept)
                {
                    context.Candidates.Add(hit);
                }

                run.Note($"{dropped.Count} compiled records resting on documents the caller may not read were left out.");
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    private static List<DocumentId> Sources(IndexRecord record) =>
        record.Fields.TryGetValue(IndexFields.SourceDocuments, out var value)
            ? [.. RecordFields.List(value).Select(RecordFields.Text).Select(text => DocumentId.TryParse(text, out var id) ? id : (DocumentId?)null).OfType<DocumentId>()]
            : [];
}

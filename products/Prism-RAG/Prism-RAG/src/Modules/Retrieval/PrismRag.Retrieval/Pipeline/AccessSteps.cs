using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Access;
using PrismRag.Knowledge.Contracts;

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

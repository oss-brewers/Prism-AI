using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <inheritdoc cref="IKnowledgeBrowser"/>
internal sealed class KnowledgeBrowser(IDispatcher dispatcher, IDatasetCatalog catalog, IKnowledgeContext workspace, KnowledgeDbContext context) : IKnowledgeBrowser
{
    /// <summary>The most items a page holds.</summary>
    public const int MaximumLimit = 100;

    public async Task<KnowledgePage<DatasetDto>> DatasetsAsync(string? search, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current)
        {
            return new([], null);
        }

        var page = await dispatcher.QueryAsync(new ListDatasetsQuery(current, search?.Trim(), Page(cursor, limit)), cancellationToken).ConfigureAwait(false);
        return page.IsSuccess ? new(page.Value.Items, page.Value.NextCursor) : new([], null);
    }

    public async Task<Result<KnowledgePage<DocumentDto>>> DocumentsAsync(DatasetId dataset, string? search, string? status, string? cursor, int limit, CancellationToken cancellationToken)
    {
        if ((await catalog.ReadableAsync([dataset], cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            return Datasets.NotFound;
        }

        var page = await dispatcher.QueryAsync(new ListDocumentsQuery(dataset, search?.Trim(), status, Page(cursor, limit)), cancellationToken).ConfigureAwait(false);
        return page.IsSuccess ? new KnowledgePage<DocumentDto>(page.Value.Items, page.Value.NextCursor) : page.Error;
    }

    public async Task<DatasetId?> DatasetOfAsync(DocumentId document, CancellationToken cancellationToken)
    {
        var dataset = await context.Documents.AsNoTracking().Where(candidate => candidate.Id == document).Select(candidate => (DatasetId?)candidate.DatasetId)
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return dataset is { } found && (await catalog.ReadableAsync([found], cancellationToken).ConfigureAwait(false)).Count > 0 ? found : null;
    }

    private static PageRequest Page(string? cursor, int limit) =>
        new(Math.Clamp(limit, 1, MaximumLimit), string.IsNullOrWhiteSpace(cursor) ? null : cursor.Trim(), [], new Dictionary<string, string>(StringComparer.Ordinal), IncludeTotal: false);
}

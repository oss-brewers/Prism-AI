using Microsoft.EntityFrameworkCore;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Infrastructure;
using PrismRag.SharedKernel;

namespace PrismRag.Connectors.Application;

/// <summary>
/// The sync logs (FR-CON-007): the runs of a link, and of every link of a data source, newest first, each with its kind,
/// state, counters (added, updated, removed, skipped, failed) and error.
/// </summary>
internal sealed class SyncLogQueries(ConnectorsDbContext context)
{
    /// <summary>The most runs a log gives.</summary>
    public const int Limit = 100;

    public async Task<Result<IReadOnlyList<SyncRunDto>>> ForLinkAsync(Guid dataSource, Guid link, CancellationToken cancellationToken)
    {
        if (!await context.Links.AnyAsync(candidate => candidate.Id == link && candidate.DataSourceId == dataSource, cancellationToken).ConfigureAwait(false))
        {
            return DataSources.LinkNotFound;
        }

        var runs = await context.SyncRuns.AsNoTracking().Where(run => run.LinkId == link).OrderByDescending(run => run.StartedAt).Take(Limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return runs.Select(run => run.ToDto()).ToList();
    }

    public async Task<Result<IReadOnlyList<SyncRunDto>>> ForDataSourceAsync(Guid dataSource, CancellationToken cancellationToken)
    {
        if (!await context.DataSources.AnyAsync(source => source.Id == dataSource, cancellationToken).ConfigureAwait(false))
        {
            return DataSources.NotFound;
        }

        var links = context.Links.Where(link => link.DataSourceId == dataSource).Select(link => link.Id);
        var runs = await context.SyncRuns.AsNoTracking().Where(run => links.Contains(run.LinkId)).OrderByDescending(run => run.StartedAt).Take(Limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return runs.Select(run => run.ToDto()).ToList();
    }
}

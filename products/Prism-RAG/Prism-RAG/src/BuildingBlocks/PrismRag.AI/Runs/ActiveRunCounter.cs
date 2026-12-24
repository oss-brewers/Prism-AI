using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.AI.Runs;

/// <summary>
/// The runs that have not ended, across every workspace, by kind and state (<c>queued</c>, <c>running</c>,
/// <c>suspended</c>), for the system status (FR-ADM-002). It counts in a system scope of its own, audited, as the runs
/// are each a workspace's.
/// </summary>
internal sealed class ActiveRunCounter(IServiceScopeFactory scopes, SystemScope system) : IActiveWorkCounter
{
    private static readonly RunStatus[] _open = [RunStatus.Queued, RunStatus.Running, RunStatus.Suspended];

    public async Task<IReadOnlyList<ActiveWorkCount>> CountAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
        {
            return [];
        }

        var context = scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();
        using (system.Begin("The system status counts the runs of every workspace that have not ended."))
        {
            var counts = await context.Runs.AcrossWorkspaces().AsNoTracking()
                .Where(run => _open.Contains(run.Status))
                .GroupBy(run => new { run.Kind, run.Status })
                .Select(group => new { group.Key.Kind, group.Key.Status, Count = group.LongCount() })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. counts
                .OrderBy(count => count.Kind).ThenBy(count => count.Status)
                .Select(count => new ActiveWorkCount($"runs.{SnakeCase.Of(count.Kind.ToString())}", SnakeCase.Of(count.Status.ToString()), count.Count))];
        }
    }
}

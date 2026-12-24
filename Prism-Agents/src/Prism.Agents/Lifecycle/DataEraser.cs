using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Hosting;
using Prism.Agents.Memory;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Lifecycle;

/// <summary>Removes a run, a session or a user's data from every place that holds it (design 02, section 10; MEM-6, TEN-8): the run host first,
/// so that nothing of a run is left there when its record is gone, then the stores, then Prism Gateway's tags; for a user, every registered
/// <see cref="IUserDataEraser"/> as well. Each removal can run again: what is gone is not found the second time.</summary>
internal sealed class DataEraser(IServiceProvider services)
{
    private const int Page = 200;

    private readonly IRunStore _runs = services.GetRequiredService<IRunStore>();
    private readonly ISessionStore _sessions = services.GetRequiredService<ISessionStore>();
    private readonly ITenantDataStore _data = services.GetRequiredService<ITenantDataStore>();
    private readonly GatewayForgetting _gateway = new(services);
    private readonly ILogger _logger = services.GetService<ILoggerFactory>()?.CreateLogger<DataEraser>() ?? (ILogger)NullLogger.Instance;

    private IRunHost? Host => services.GetService<IRunHost>();

    /// <summary>Removes a run and, with <paramref name="withDescendants"/>, the runs it started, with their sessions of their own.</summary>
    /// <returns>The number of runs removed.</returns>
    public async ValueTask<int> EraseRunAsync(TenantId tenant, RunRecord run, bool withDescendants, CancellationToken ct)
    {
        var tree = withDescendants ? await TreeAsync(tenant, run, ct) : [run];

        // The runs a run started first, so that a parent is never removed before its children.
        foreach (var record in tree.OrderByDescending(r => r.Depth))
        {
            await EraseHostAsync(tenant, record.Id, ct);
            if (record.Id != run.Id && record.Session != run.Session)
            {
                // A child run has a session of its own (WP-7.1), which goes with it.
                await _sessions.DeleteAsync(tenant, record.Session, ct);
            }
            else
            {
                await _runs.DeleteAsync(tenant, record.Id, ct);
            }

            await _gateway.ForgetRunAsync(tenant, record.Id, ct);
        }

        return tree.Count;
    }

    /// <summary>Removes a session with its messages and state, its runs and the runs they started.</summary>
    /// <returns>The number of runs removed.</returns>
    public async ValueTask<int> EraseSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        var count = 0;
        foreach (var run in await AllAsync(tenant, new RunQuery { Session = session }, ct))
        {
            foreach (var child in (await TreeAsync(tenant, run, ct)).Where(r => r.Id != run.Id).OrderByDescending(r => r.Depth))
            {
                await EraseHostAsync(tenant, child.Id, ct);
                if (child.Session != session)
                {
                    await _sessions.DeleteAsync(tenant, child.Session, ct);
                }

                await _gateway.ForgetRunAsync(tenant, child.Id, ct);
                count++;
            }

            await EraseHostAsync(tenant, run.Id, ct);
            await _gateway.ForgetRunAsync(tenant, run.Id, ct);
            count++;
        }

        // The session's messages, state, runs and files go in one deletion of the store (MEM-6).
        await _sessions.DeleteAsync(tenant, session, ct);
        await _gateway.ForgetSessionAsync(tenant, session, ct);
        return count;
    }

    /// <summary>Removes a user's sessions and runs, and what every registered eraser holds for the user.</summary>
    /// <returns>The sessions and runs removed, and the erasers called.</returns>
    public async ValueTask<(int Sessions, int Runs, int Erasers)> EraseUserAsync(TenantId tenant, UserId user, CancellationToken ct)
    {
        int sessions = 0, runs = 0;
        while (true)
        {
            var page = await _sessions.ListAsync(tenant, new SessionQuery { User = user, Limit = Page }, ct);
            foreach (var session in page.Items)
            {
                runs += await EraseSessionAsync(tenant, session.Id, ct);
                sessions++;
            }

            if (page.Items.Count < Page)
            {
                break;
            }
        }

        var seen = new HashSet<RunId>();
        while (await _data.ListRunsOfUserAsync(tenant, user, Page, ct) is { Count: > 0 } left && left.Select(seen.Add).ToList().Contains(true))
        {
            foreach (var id in left)
            {
                if (await _runs.GetAsync(tenant, id, ct) is { } run)
                {
                    runs += await EraseRunAsync(tenant, run, withDescendants: true, ct);
                }
            }
        }

        var erasers = await EraseMemoryAsync(tenant, user, ct);
        await _gateway.ForgetUserAsync(tenant, user, ct);
        return (sessions, runs, erasers);
    }

    /// <summary>Has every registered eraser remove what it holds for the user (MEM-6).</summary>
    /// <returns>The number of erasers called.</returns>
    public async ValueTask<int> EraseMemoryAsync(TenantId tenant, UserId user, CancellationToken ct)
    {
        var erasers = services.GetServices<IUserDataEraser>().Distinct().ToList();
        foreach (var eraser in erasers)
        {
            await eraser.EraseAsync(tenant, user, ct);
        }

        return erasers.Count;
    }

    /// <summary>The runs of a session, or of another query, every page.</summary>
    public async ValueTask<List<RunRecord>> AllAsync(TenantId tenant, RunQuery query, CancellationToken ct)
    {
        var all = new List<RunRecord>();
        string? cursor = null;
        do
        {
            var page = await _runs.ListAsync(tenant, query with { Limit = Page, Cursor = cursor }, ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }

    // The run and every run it started, directly or through others.
    private async ValueTask<List<RunRecord>> TreeAsync(TenantId tenant, RunRecord run, CancellationToken ct)
    {
        var tree = await AllAsync(tenant, new RunQuery { RootRun = run.RootRun }, ct);
        var inside = new HashSet<RunId> { run.Id };
        var result = new List<RunRecord> { run };
        bool grew;
        do
        {
            grew = false;
            foreach (var record in tree.Where(r => r.ParentRun is { } parent && inside.Contains(parent) && !inside.Contains(r.Id)))
            {
                inside.Add(record.Id);
                result.Add(record);
                grew = true;
            }
        }
        while (grew);
        return result;
    }

    private async ValueTask EraseHostAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        if (Host is { } host)
        {
            await host.EraseAsync(tenant, run, ct);
        }
        else
        {
            _logger.LogDebug("No run host is registered; nothing of the run {Run} is held by one.", run);
        }
    }
}

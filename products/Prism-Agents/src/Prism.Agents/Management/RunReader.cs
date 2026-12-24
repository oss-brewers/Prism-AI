using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Security;
using Prism.Agents.Storage;

namespace Prism.Agents.Management;

/// <summary>Reads runs for a caller (design 04, section 11; AGT-13): one run with its status from the run host (<see cref="RunStatusResolver"/>),
/// a list from the run records, the result from the journal (<see cref="RunResultBuilder"/>), the steps and tool calls from the journal, and
/// the events from the host. Each member finds the run in the caller's tenant before it checks <c>runs.read</c>, and leaves the content out
/// for a caller without <c>runs.read_content</c> (<see cref="RunContent"/>).</summary>
internal sealed class RunReader(CallerAccess access, IRunStore runs, IStepJournal journal, ISessionStore sessions, IRunHost host, ILogger<RunReader>? logger = null)
    : IRunReader
{
    /// <summary>The source registries, from which a result's sources and citations are read (WP-5.7).</summary>
    public Knowledge.ISourceRegistries? Sources { get; init; }

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public async ValueTask<RunRecord?> GetAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct)
    {
        var (tenant, record) = await access.FindAsync(caller, run, ct);
        if (record is null)
        {
            return null;
        }

        await access.Gate.DemandAsync(caller, tenant, Permissions.RunsRead, ResourceRef.Run(run), ct);
        var resolution = RunStatusResolver.Resolve(record, await host.GetStateAsync(tenant, run, ct));
        if (resolution.Stale)
        {
            _logger.LogDebug("The record of the run {Run} says {Projected}; its host says {Status}. The projection lags.", run, record.Status, resolution.Record.Status);
        }

        return await ContentAsync(caller, tenant, run, ct) ? resolution.Record : RunContent.Strip(resolution.Record);
    }

    public async ValueTask<Page<RunRecord>> ListAsync(ClaimsPrincipal caller, RunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > Page<RunRecord>.MaxSize)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.Limit, $"A page holds from 1 to {Page<RunRecord>.MaxSize} runs.");
        }

        var tenant = await access.TenantAsync(caller, ct);
        await access.Gate.DemandAsync(caller, tenant, Permissions.RunsRead, null, ct);
        var page = await runs.ListAsync(tenant, query, ct);
        return await access.Gate.IsGrantedAsync(caller, tenant, Permissions.RunsReadContent, null, ct)
            ? page
            : page with { Items = [.. page.Items.Select(RunContent.Strip)] };
    }

    public ValueTask<Page<RunRecord>> ListAcrossTenantsAsync(ClaimsPrincipal caller, ManagementRunQuery query, CancellationToken ct) =>
        ManagementAccess.Of(access.Services).ListRunsAsync(caller, query, ct);

    public async ValueTask<RunResult?> GetResultAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct)
    {
        var (tenant, record) = await access.FindAsync(caller, run, ct);
        if (record is null)
        {
            return null;
        }

        await access.Gate.DemandAsync(caller, tenant, Permissions.RunsRead, ResourceRef.Run(run), ct);
        var result = await new RunResultBuilder(runs, journal, sessions, host) { Sources = Sources }.BuildAsync(tenant, run, ct);
        return await ContentAsync(caller, tenant, run, ct) ? result : RunContent.Strip(result);
    }

    public async ValueTask<IReadOnlyList<StepRecord>> ReadStepsAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct)
    {
        var record = await access.DemandAsync(caller, run, Permissions.RunsRead, ct);
        var steps = new List<StepRecord>();

        // Steps are numbered from 0 with no gap; the one after the last committed may hold a recorded response that is not yet committed.
        for (var index = 0; index <= record.NextStep; index++)
        {
            if ((await journal.ReadAsync(record.Tenant, run, index, ct)).Step is not { } step)
            {
                break;
            }

            steps.Add(step);
        }

        return await ContentAsync(caller, record.Tenant, run, ct) ? steps : [.. steps.Select(RunContent.Strip)];
    }

    public async ValueTask<IReadOnlyList<ToolCallView>> ReadToolCallsAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct) =>
        [.. (await ReadStepsAsync(caller, run, ct)).SelectMany(s => s.Calls.OrderBy(c => c.Ordinal))];

    public ValueTask<StepReconstruction?> ReconstructStepAsync(ClaimsPrincipal caller, RunId run, int stepIndex, CancellationToken ct) =>
        new StepReconstructor(access, journal, sessions).ReconstructAsync(caller, run, stepIndex, ct);

    public async IAsyncEnumerable<RunEvent> ReadEventsAsync(ClaimsPrincipal caller, RunId run, long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        var record = await access.DemandAsync(caller, run, Permissions.RunsRead, ct);
        var content = await ContentAsync(caller, record.Tenant, run, ct);
        await foreach (var e in host.ReadEventsAsync(record.Tenant, run, afterSequence, follow, ct))
        {
            if ((content ? e.Event : RunContent.Strip(e.Event)) is { } visible)
            {
                yield return visible;
            }
        }
    }

    private ValueTask<bool> ContentAsync(ClaimsPrincipal caller, Tenancy.TenantId tenant, RunId run, CancellationToken ct) =>
        access.Gate.IsGrantedAsync(caller, tenant, Permissions.RunsReadContent, ResourceRef.Run(run), ct);
}

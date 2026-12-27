using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Domain;
using PrismRag.Platform.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// The tenants the Platform module knows (C3.5): a tenant is active unless an operator suspended it or it is being erased;
/// the tenants with data are those with a row, a setting, a limit or a counter. What a tenant's state is, is read at most
/// once every few seconds on each host, as the principal middleware asks it on every request.
/// </summary>
internal sealed class TenantDirectory(IServiceScopeFactory scopes, SystemScope system, TimeProvider clock) : IWorkspaceDirectory
{
    private static readonly TimeSpan _remembered = TimeSpan.FromSeconds(5);

    private const string Known = """
        SELECT tenant_id AS "Value" FROM tenants
        UNION SELECT workspace_id FROM tenant_settings
        UNION SELECT workspace_id FROM quotas
        UNION SELECT workspace_id FROM quota_usage
        """;

    private readonly ConcurrentDictionary<WorkspaceId, (bool Active, DateTimeOffset ReadAt)> _states = new();

    public async Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
        {
            return [];
        }

        using var crossing = system.Begin("Lists the tenants the deployment keeps data of, for the retention passes");
        var ids = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Database.SqlQueryRaw<Guid>(Known).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. ids.Select(WorkspaceId.FromGuid)];
    }

    public async Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (_states.TryGetValue(workspace, out var known) && now - known.ReadAt < _remembered)
        {
            return known.Active;
        }

        await using var scope = scopes.CreateAsyncScope();
        var active = scope.ServiceProvider.GetService<PersistenceOptions>() is null
            || await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Tenants.AsNoTracking()
                .Where(tenant => tenant.TenantId == workspace).Select(tenant => tenant.State).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) is null or TenantStates.Active;
        _states[workspace] = (active, now);
        return active;
    }

    /// <summary>Forgets what this host read of a tenant, after a change of its state here.</summary>
    public void Forget(WorkspaceId workspace) => _states.TryRemove(workspace, out _);
}

/// <summary>
/// An operator's administration of a tenant (design 09, section 3; L10): its name and state, and its erasure, which marks
/// it as erasing, so that its credentials are refused at once, and schedules the job that removes its data.
/// </summary>
internal sealed class TenantAdministration(PlatformDbContext context, IJobScheduler jobs, TenantDirectory directory, TimeProvider clock)
{
    public async Task<TenantResponse> GetAsync(WorkspaceId tenant, CancellationToken cancellationToken)
    {
        var row = await context.Tenants.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        return Response(tenant, row);
    }

    public async Task<Result<TenantResponse>> UpdateAsync(WorkspaceId tenant, UpdateTenantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.State is { } state && !TenantStates.IsSettable(state))
        {
            return new ValidationError([new("state", "A tenant is set 'active' or 'suspended'; erasing it is :erase.")], TenantErrorCodes.InvalidState);
        }

        if (request.DisplayName is { Length: > Tenant.MaximumDisplayNameLength })
        {
            return new ValidationError([new("displayName", $"A name is at most {Tenant.MaximumDisplayNameLength} characters.")]);
        }

        var now = clock.GetUtcNow();
        var row = await context.Tenants.SingleOrDefaultAsync(candidate => candidate.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        if (row?.State == TenantStates.Erasing)
        {
            return Error.Conflict(TenantErrorCodes.Erasing, "The tenant is being erased.");
        }

        if (row is null)
        {
            row = new Tenant(tenant, now);
            context.Tenants.Add(row);
        }

        if (request.DisplayName is not null)
        {
            row.Rename(request.DisplayName, now);
        }

        if (request.State is { } changed)
        {
            row.Change(changed, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        directory.Forget(tenant);
        return Response(tenant, row);
    }

    public async Task<TenantResponse> EraseAsync(WorkspaceId tenant, UserId? requestedBy, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var row = await context.Tenants.SingleOrDefaultAsync(candidate => candidate.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new Tenant(tenant, now);
            context.Tenants.Add(row);
        }

        row.Change(TenantStates.Erasing, now);
        jobs.Schedule(context, TenantErasureJob.Envelope(tenant, requestedBy, new IdFactory(clock)));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        directory.Forget(tenant);
        return Response(tenant, row);
    }

    private static TenantResponse Response(WorkspaceId tenant, Tenant? row) =>
        new(tenant.ToString(), row?.DisplayName, row?.State ?? TenantStates.Active, row?.UpdatedAt);
}

/// <summary>
/// An operator's crossing into the tenant an <c>admin/tenants/{tenant}</c> route names: the request acts in the tenant of
/// the operator's own credential, so the crossing opens an audited system scope and narrows it to the tenant named, in
/// which that tenant's rows are read and written.
/// </summary>
internal sealed class OperatorScope(SystemScope system, IWorkspaceContext workspace)
{
    public IDisposable Enter(WorkspaceId tenant)
    {
        var crossing = system.Begin($"An operator acts in tenant {tenant}");
        return new Crossing(crossing, WorkspaceScope.Begin(tenant, workspace.User, WorkspaceRole.Owner));
    }

    private sealed class Crossing(IDisposable system, IDisposable tenant) : IDisposable
    {
        public void Dispose()
        {
            tenant.Dispose();
            system.Dispose();
        }
    }
}

/// <summary>The erasure of a tenant's data (L09, section 9).</summary>
internal sealed record TenantErasureJob(WorkspaceId Tenant, UserId? RequestedBy) : IJobPayload<TenantErasureJob>
{
    /// <summary>The queue the job runs in: the one the ingestion workers serve, as they own the index records and blobs it removes.</summary>
    public const string Queue = "ingestion";

    private const string RequestedByKey = "requestedBy";

    public static string JobType => "platform.tenant_erasure";

    public static TenantErasureJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new TenantErasureJob(
            envelope.Workspace.GetValueOrDefault(),
            envelope.Routing.TryGetValue(RequestedByKey, out var user) && UserId.TryParse(user, out var parsed) ? parsed : null);
    }

    public static JobEnvelope Envelope(WorkspaceId tenant, UserId? requestedBy, IdFactory ids) => new()
    {
        JobId = ids.NewGuid().ToString("N"),
        Queue = Queue,
        JobType = JobType,
        // The job runs in the tenant's own scope, so that each step sees that tenant and no other.
        Workspace = tenant,
        FairShareKey = tenant.ToString(),
        Routing = requestedBy is { } user ? new Dictionary<string, string> { [RequestedByKey] = user.ToString() } : new Dictionary<string, string>(),
    };
}

/// <summary>
/// Removes an erased tenant's data (L09, section 9; NFR-PRIV-003): what each module keeps outside its rows, through its
/// <see cref="IWorkspaceDataEraser"/> (index records, keys); its blobs by their prefix; its rows in every table with the
/// tenant policy; then its row here, so that a credential that names it later starts afresh; and records the completion.
/// Each step can run again, so an erasure that stopped half way finishes on its next attempt.
/// </summary>
internal sealed class TenantErasureJobHandler(
    PlatformDbContext context,
    IEnumerable<IWorkspaceDataEraser> erasers,
    WorkspaceRowEraser rows,
    TenantDirectory directory,
    IServiceProvider services,
    IBlobStore? blobs = null) : IJobHandler<TenantErasureJob>
{
    public async Task<JobOutcome> HandleAsync(TenantErasureJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var state = await context.Tenants.AsNoTracking().Where(tenant => tenant.TenantId == payload.Tenant).Select(tenant => tenant.State).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            return JobOutcome.Completed;
        }

        if (state != TenantStates.Erasing)
        {
            return JobOutcome.Fail($"The tenant {payload.Tenant} is not being erased; only an erased tenant's data is removed.");
        }

        var used = erasers.ToList();
        foreach (var eraser in used)
        {
            await eraser.EraseAsync(payload.Tenant, cancellationToken).ConfigureAwait(false);
        }

        var removedBlobs = 0;
        if (blobs is not null)
        {
            await foreach (var blob in blobs.ListAsync(BlobPrefix.ForWorkspace(payload.Tenant), cancellationToken).ConfigureAwait(false))
            {
                removedBlobs += await blobs.DeleteAsync(blob.Key, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
        }

        var removedRows = await rows.EraseAsync(payload.Tenant, cancellationToken).ConfigureAwait(false);
        await context.Tenants.Where(tenant => tenant.TenantId == payload.Tenant).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        directory.Forget(payload.Tenant);
        await AuditTrail.AppendSuccessAsync(
            services,
            "tenant.erased",
            payload.Tenant,
            payload.RequestedBy,
            "tenant",
            payload.Tenant.ToString(),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["rows"] = removedRows.Values.Sum().ToString(CultureInfo.InvariantCulture),
                ["blobs"] = removedBlobs.ToString(CultureInfo.InvariantCulture),
                ["erasers"] = string.Join(",", used.Select(eraser => eraser.Name)),
            },
            cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }
}

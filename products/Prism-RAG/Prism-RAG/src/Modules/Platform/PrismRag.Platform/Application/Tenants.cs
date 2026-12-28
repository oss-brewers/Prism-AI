using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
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
/// once every few seconds on each host, as the principal middleware asks it on every request and the job workers on
/// every job.
/// </summary>
internal sealed class TenantDirectory(IServiceScopeFactory scopes, SystemScope system, TimeProvider clock) : ITenantDirectory
{
    private static readonly TimeSpan _remembered = TimeSpan.FromSeconds(5);

    private const string Known = """
        SELECT tenant_id AS "Value" FROM tenants
        UNION SELECT tenant_id FROM tenant_settings
        UNION SELECT tenant_id FROM quotas
        UNION SELECT tenant_id FROM quota_usage
        """;

    private readonly ConcurrentDictionary<TenantId, (TenantLifecycleState State, DateTimeOffset ReadAt)> _states = new();

    public async Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
        {
            return [];
        }

        using var crossing = system.Begin("Lists the tenants the deployment keeps data of, for the retention passes");
        var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var ids = await context.Database.SqlQueryRaw<string>(Known).ToListAsync(cancellationToken).ConfigureAwait(false);
        var erasing = await context.Tenants.AsNoTracking().Where(tenant => tenant.State == TenantStates.Erasing).Select(tenant => tenant.TenantId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. ids.Where(id => TenantId.IsValid(id)).Select(id => new TenantId(id)).Except(erasing)];
    }

    public async Task<IReadOnlyList<string>> OwnDomainsAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<PersistenceOptions>() is null)
        {
            return [];
        }

        var stored = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Tenants.AsNoTracking()
            .Where(row => row.TenantId == tenant).Select(row => row.OwnDomains).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return stored ?? [];
    }

    public async Task<bool> IsActiveAsync(TenantId tenant, CancellationToken cancellationToken) =>
        await StateAsync(tenant, cancellationToken).ConfigureAwait(false) == TenantLifecycleState.Active;

    public async Task<TenantLifecycleState> StateAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (_states.TryGetValue(tenant, out var known) && now - known.ReadAt < _remembered)
        {
            return known.State;
        }

        await using var scope = scopes.CreateAsyncScope();
        var stored = scope.ServiceProvider.GetService<PersistenceOptions>() is null
            ? null
            : await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Tenants.AsNoTracking()
                .Where(row => row.TenantId == tenant).Select(row => row.State).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var state = stored switch
        {
            TenantStates.Suspended => TenantLifecycleState.Suspended,
            TenantStates.Erasing => TenantLifecycleState.Erasing,
            _ => TenantLifecycleState.Active,
        };
        _states[tenant] = (state, now);
        return state;
    }

    /// <summary>Forgets what this host read of a tenant, after a change of its state here.</summary>
    public void Forget(TenantId tenant) => _states.TryRemove(tenant, out _);
}

/// <summary>
/// An operator's administration of a tenant (design 09, section 3; L10): its name and state, and its erasure, which marks
/// it as erasing, so that its credentials are refused at once with 410 and its queued jobs are dropped, and starts the
/// operation and the job that remove its data. The operation is the operator's, in the tenant of the operator's own
/// credential, so that it outlives the tenant it erases and the operator follows it at <c>/operations/{id}</c>.
/// </summary>
internal sealed partial class TenantAdministration(PlatformDbContext context, IJobScheduler jobs, TenantDirectory directory, IWorkspaceContext caller, TimeProvider clock)
{
    public async Task<TenantResponse> GetAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var row = await context.Tenants.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        return Response(tenant, row);
    }

    public async Task<Result<TenantResponse>> UpdateAsync(TenantId tenant, UpdateTenantRequest request, CancellationToken cancellationToken)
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

        if (request.OwnDomains is { } domains && OwnDomainProblem(domains) is { } problem)
        {
            return new ValidationError([new("ownDomains", problem)]);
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

        if (request.OwnDomains is { } own)
        {
            row.SetOwnDomains(own, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        directory.Forget(tenant);
        return Response(tenant, row);
    }

    /// <summary>Marks the tenant as erasing and starts its erasure: the operation the operator follows, and its job.</summary>
    public async Task<Result<OperationResponse>> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        if (caller.Current is not { } own)
        {
            throw new InvalidOperationException("An erasure is asked for in the tenant of the operator's credential.");
        }

        if (own == tenant)
        {
            return Error.Conflict(TenantErrorCodes.EraseOwnTenant, "A tenant is not erased with a credential of its own: its operation would be erased with it. Erase it with an operator's credential of another tenant.");
        }

        var now = clock.GetUtcNow();
        var id = new IdFactory(clock).NewGuid();
        var operation = new Operation(id, TenantErasure.EraseOperationKind, tenant.ToString(), caller.User, now);
        context.Operations.Add(operation);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // The tenants table is outside every tenant's scope; the job runs in the erased tenant's, and finds the operation in the operator's.
        var row = await context.Tenants.SingleOrDefaultAsync(candidate => candidate.TenantId == tenant, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new Tenant(tenant, now);
            context.Tenants.Add(row);
        }

        row.Change(TenantStates.Erasing, now);
        jobs.Schedule(context, TenantErasureJob.Envelope(new TenantErasureJob(tenant, id, own, caller.User)));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        directory.Forget(tenant);
        return OperationTracker.ToResponse(operation);
    }

    private static TenantResponse Response(TenantId tenant, Tenant? row) =>
        new(tenant.ToString(), row?.DisplayName, row?.State ?? TenantStates.Active, row?.UpdatedAt) { OwnDomains = row?.OwnDomains ?? [] };

    // A domain is a host name: labels of letters, digits and hyphens, at most 253 characters in all.
    private static string? OwnDomainProblem(IReadOnlyList<string> domains)
    {
        if (domains.Count > Tenant.MaximumOwnDomains)
        {
            return $"A tenant has at most {Tenant.MaximumOwnDomains} own domains.";
        }

        return domains.FirstOrDefault(domain => domain is null || !OwnDomainPattern().IsMatch(domain.Trim())) is { } bad
            ? $"'{bad}' is not a domain such as example.org."
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?=.{1,253}$)([A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+[A-Za-z]{2,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex OwnDomainPattern();
}

/// <summary>
/// A job's crossing into a tenant other than the one it runs in, such as the erasure's: an audited system scope narrowed
/// to that tenant. Jobs take it in place of the system scope itself, which no handler may hold.
/// </summary>
internal sealed class TenantCrossing(SystemScope system)
{
    public IDisposable Into(TenantId tenant, string reason) => OperatorScope.Into(system, tenant, reason);
}

/// <summary>
/// An operator's crossing into the tenant an <c>admin/tenants/{tenant}</c> route names: the request acts in the tenant of
/// the operator's own credential, so the crossing opens an audited system scope and narrows it to the tenant named, in
/// which that tenant's rows are read and written.
/// </summary>
internal sealed class OperatorScope(SystemScope system, IWorkspaceContext workspace)
{
    public IDisposable Enter(TenantId tenant)
    {
        var crossing = system.Begin($"An operator acts in tenant {tenant}");
        return new Crossing(crossing, WorkspaceScope.Begin(tenant, workspace.User, WorkspaceRole.Owner));
    }

    /// <summary>Opens a system scope narrowed to a tenant, for work that crosses into it from another, such as a job.</summary>
    public static IDisposable Into(SystemScope system, TenantId tenant, string reason)
    {
        ArgumentNullException.ThrowIfNull(system);
        var crossing = system.Begin(reason);
        return new Crossing(crossing, WorkspaceScope.Begin(tenant));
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

/// <summary>
/// The erasure of a tenant's data (L09, section 9): <c>tenant.erase</c>, on the ingestion workers' queue, in the erased
/// tenant's scope; it names the operation it reports on and the operator's tenant that operation is in.
/// </summary>
internal sealed record TenantErasureJob(TenantId Tenant, Guid Operation, TenantId OperatorTenant, string? RequestedBy) : IJobPayload<TenantErasureJob>
{
    /// <summary>The queue the job runs in: the one the ingestion workers serve, as they own the index records and blobs it removes.</summary>
    public const string Queue = "ingestion";

    private const string OperationKey = "operation";
    private const string OperatorKey = "operatorTenant";
    private const string RequestedByKey = "requestedBy";

    public static string JobType => TenantErasure.EraseJobType;

    public static TenantErasureJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new TenantErasureJob(
            envelope.Workspace.GetValueOrDefault(),
            Guid.Parse(envelope.Routing[OperationKey]),
            TenantId.Parse(envelope.Routing[OperatorKey]),
            envelope.Routing.TryGetValue(RequestedByKey, out var user) && Subjects.IsValid(user) ? user : null);
    }

    public static JobEnvelope Envelope(TenantErasureJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var routing = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [OperationKey] = job.Operation.ToString(),
            [OperatorKey] = job.OperatorTenant.ToString(),
        };
        if (job.RequestedBy is { } user)
        {
            routing[RequestedByKey] = user;
        }

        return new JobEnvelope
        {
            JobId = job.Operation.ToString("N"),
            Queue = Queue,
            JobType = JobType,
            // The job runs in the tenant's own scope, so that each step sees that tenant and no other.
            Workspace = job.Tenant,
            FairShareKey = job.Tenant.ToString(),
            Routing = routing,
        };
    }
}

/// <summary>A point in a tenant's erasure where a test interrupts it, to prove that it resumes.</summary>
internal interface ITenantErasureObserver
{
    /// <summary>Called before each step that is not done yet.</summary>
    Task BeforeStepAsync(TenantId tenant, string step, CancellationToken cancellationToken);
}

/// <summary>
/// Removes an erased tenant's data (L09, section 9; NFR-PRIV-003) as an operation that resumes. The steps, in order: the
/// index records of every module (<see cref="TenantDataStore.Index"/>); the secrets the tenant's rows refer to, before
/// those rows; the blobs under the tenant's prefix; the rows of each module in <see cref="TenantErasure.ModuleOrder"/>,
/// since no cascade does it; a check that every table, the blob prefix and every <see cref="IDeletionProbe"/> find
/// nothing of the tenant; then the tenant's own row, so that a credential that names it later starts afresh. Each step
/// is recorded on the operation as it ends, with what it removed, so a job that stopped half way resumes at the step it
/// stopped in; every step deletes by tenant, so repeating one is safe. A check that finds something runs the erasers
/// again, at most twice; what remains then fails the operation and leaves the tenant erasing, for the operator to retry.
/// </summary>
internal sealed partial class TenantErasureJobHandler(
    IEnumerable<ITenantDataEraser> erasers,
    DeletionCompletenessChecker checker,
    TenantDirectory directory,
    IServiceScopeFactory scopes,
    TenantCrossing crossing,
    IServiceProvider services,
    TimeProvider clock,
    ILogger<TenantErasureJobHandler> logger,
    IBlobStore? blobs = null,
    ITenantErasureObserver? observer = null) : IJobHandler<TenantErasureJob>
{
    /// <summary>The steps that come before the modules' rows.</summary>
    public const string IndexStep = "index";

    /// <summary>The step of the secrets.</summary>
    public const string SecretsStep = "secrets";

    /// <summary>The step of the blobs.</summary>
    public const string BlobsStep = "blobs";

    /// <summary>The check that nothing remains.</summary>
    public const string VerifyStep = "verify";

    /// <summary>The removal of the tenant's own row.</summary>
    public const string TenantStep = "tenant";

    /// <summary>The prefix of the step of a module's rows.</summary>
    public const string RowsStep = "rows:";

    private const int MaximumPasses = 3;

    private readonly ITenantDataEraser[] _erasers = [.. erasers];

    /// <summary>Every step, in order, for the erasers registered.</summary>
    public IReadOnlyList<string> Steps =>
    [
        IndexStep,
        SecretsStep,
        BlobsStep,
        .. _erasers.Where(eraser => eraser.Store == TenantDataStore.Rows).Select(eraser => eraser.Module).Distinct(StringComparer.Ordinal)
            .OrderBy(TenantErasure.OrderOf).ThenBy(module => module, StringComparer.Ordinal).Select(module => RowsStep + module),
        VerifyStep,
        TenantStep,
    ];

    public async Task<JobOutcome> HandleAsync(TenantErasureJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var progress = await ReadAsync(payload, cancellationToken).ConfigureAwait(false);
        if (progress is null)
        {
            return JobOutcome.Completed;
        }

        var state = await StateAsync(payload.Tenant, cancellationToken).ConfigureAwait(false);
        if (state != TenantStates.Erasing && !(state is null && progress.Steps.Contains(VerifyStep, StringComparer.Ordinal)))
        {
            await FailAsync(payload, Error.Conflict(TenantErrorCodes.Erasing, $"The tenant {payload.Tenant} is not being erased; only an erasing tenant's data is removed."), cancellationToken).ConfigureAwait(false);
            return JobOutcome.Completed;
        }

        var steps = Steps;
        for (var pass = 1; ; pass++)
        {
            foreach (var step in steps.Where(step => !progress.Steps.Contains(step, StringComparer.Ordinal)))
            {
                if (observer is not null)
                {
                    await observer.BeforeStepAsync(payload.Tenant, step, cancellationToken).ConfigureAwait(false);
                }

                progress = await RunAsync(payload, step, progress, cancellationToken).ConfigureAwait(false);
                if (step == VerifyStep && progress.Remnants.Count > 0)
                {
                    break;
                }

                var done = progress.Steps.Count;
                await RecordAsync(payload, progress, done * 100 / (steps.Count + 1), $"Erased: {step}.", cancellationToken).ConfigureAwait(false);
            }

            if (progress.Remnants.Count == 0)
            {
                break;
            }

            LogRemnants(logger, payload.Tenant, pass, string.Join("; ", progress.Remnants.Select(remnant => $"{remnant.Store} {remnant.Location}: {remnant.Count}")));
            if (pass >= MaximumPasses)
            {
                await RecordAsync(payload, progress, 99, "Something of the tenant remains after the erasure.", cancellationToken).ConfigureAwait(false);
                await FailAsync(payload, Error.Conflict(TenantErrorCodes.EraseIncomplete, "Something of the tenant remains after its erasure; the operation's result lists it. Ask for the erasure again."), cancellationToken).ConfigureAwait(false);
                return JobOutcome.Completed;
            }

            // What the check found was written after its eraser had passed, by work that was running: the erasers go again.
            progress = progress with { Steps = [] };
        }

        await CompleteAsync(payload, progress, cancellationToken).ConfigureAwait(false);
        return JobOutcome.Completed;
    }

    private async Task<TenantErasureResult> RunAsync(TenantErasureJob payload, string step, TenantErasureResult progress, CancellationToken cancellationToken)
    {
        var stores = new Dictionary<string, long>(progress.Stores, StringComparer.Ordinal);
        var modules = new Dictionary<string, long>(progress.Modules, StringComparer.Ordinal);
        IReadOnlyList<DeletionRemnant> remnants = progress.Remnants;
        using (crossing.Into(payload.Tenant, $"erasure of tenant {payload.Tenant}: {step}"))
        {
            switch (step)
            {
                case IndexStep:
                    await EraseAsync(payload.Tenant, TenantDataStore.Index, null, stores, modules, cancellationToken).ConfigureAwait(false);
                    break;
                case SecretsStep:
                    await EraseAsync(payload.Tenant, TenantDataStore.Secrets, null, stores, modules, cancellationToken).ConfigureAwait(false);
                    break;
                case BlobsStep:
                    stores["blobs"] = stores.GetValueOrDefault("blobs") + await EraseBlobsAsync(payload.Tenant, cancellationToken).ConfigureAwait(false);
                    break;
                case VerifyStep:
                    var report = await checker.CheckAsync(new DeletionTarget(DeletionTargetKind.Tenant, payload.Tenant, payload.Tenant.ToString(), Guid.Empty), cancellationToken).ConfigureAwait(false);
                    remnants = report.Remnants;
                    break;
                case TenantStep:
                    await using (var scope = scopes.CreateAsyncScope())
                    {
                        await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Tenants.Where(tenant => tenant.TenantId == payload.Tenant).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                    }

                    directory.Forget(payload.Tenant);
                    break;
                default:
                    await EraseAsync(payload.Tenant, TenantDataStore.Rows, step[RowsStep.Length..], stores, modules, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        var steps = remnants.Count > 0 && step == VerifyStep ? progress.Steps : [.. progress.Steps, step];
        return new TenantErasureResult(steps, stores, modules, remnants);
    }

    private async Task EraseAsync(TenantId tenant, TenantDataStore store, string? module, Dictionary<string, long> stores, Dictionary<string, long> modules, CancellationToken cancellationToken)
    {
        foreach (var eraser in _erasers.Where(eraser => eraser.Store == store && (module is null || string.Equals(eraser.Module, module, StringComparison.Ordinal))))
        {
            var removed = await eraser.EraseAsync(tenant, cancellationToken).ConfigureAwait(false);
            var name = TenantErasure.NameOf(store);
            stores[name] = stores.GetValueOrDefault(name) + removed;
            modules[eraser.Name] = modules.GetValueOrDefault(eraser.Name) + removed;
        }
    }

    private async Task<long> EraseBlobsAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        if (blobs is null)
        {
            return 0;
        }

        long removed = 0;
        var keys = new List<BlobKey>();
        await foreach (var blob in blobs.ListAsync(BlobPrefix.ForWorkspace(tenant), cancellationToken).ConfigureAwait(false))
        {
            keys.Add(blob.Key);
        }

        foreach (var key in keys)
        {
            removed += await blobs.DeleteAsync(key, cancellationToken).ConfigureAwait(false) ? 1 : 0;
        }

        return removed;
    }

    private async Task<string?> StateAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Tenants.AsNoTracking()
            .Where(row => row.TenantId == tenant).Select(row => row.State).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    // The operation is in the operator's tenant: it is read and written across the tenant the job runs in.
    private async Task<TenantErasureResult?> ReadAsync(TenantErasureJob payload, CancellationToken cancellationToken)
    {
        using (crossing.Into(payload.OperatorTenant, $"erasure of tenant {payload.Tenant}: its operation"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var operation = await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().Operations.AsNoTracking()
                .SingleOrDefaultAsync(row => row.Id == payload.Operation, cancellationToken).ConfigureAwait(false);
            if (operation is null || operation.Status != OperationStatus.Running)
            {
                return null;
            }

            return operation.Result is { Length: > 0 } json
                ? JsonSerializer.Deserialize<TenantErasureResult>(json, JsonSerializerOptions.Web)
                : new TenantErasureResult([], new Dictionary<string, long>(StringComparer.Ordinal), new Dictionary<string, long>(StringComparer.Ordinal), []);
        }
    }

    private Task RecordAsync(TenantErasureJob payload, TenantErasureResult progress, int percent, string message, CancellationToken cancellationToken) =>
        ChangeAsync(payload, (operation, now) => operation.Record(JsonSerializer.Serialize(progress, JsonSerializerOptions.Web), percent, message, now), cancellationToken);

    private Task FailAsync(TenantErasureJob payload, Error error, CancellationToken cancellationToken) =>
        ChangeAsync(payload, (operation, now) => operation.Fail(error, now), cancellationToken);

    private async Task CompleteAsync(TenantErasureJob payload, TenantErasureResult progress, CancellationToken cancellationToken)
    {
        await ChangeAsync(payload, (operation, now) => operation.Complete(JsonSerializer.Serialize(progress, JsonSerializerOptions.Web), now), cancellationToken).ConfigureAwait(false);
        using (crossing.Into(payload.OperatorTenant, $"erasure of tenant {payload.Tenant}: its audit record"))
        {
            var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["operation"] = payload.Operation.ToString() };
            foreach (var (store, count) in progress.Stores)
            {
                details[store] = count.ToString(CultureInfo.InvariantCulture);
            }

            await AuditTrail.AppendSuccessAsync(services, "tenant.erased", payload.OperatorTenant, payload.RequestedBy, "tenant", payload.Tenant.ToString(), details, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ChangeAsync(TenantErasureJob payload, Action<Operation, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        using (crossing.Into(payload.OperatorTenant, $"erasure of tenant {payload.Tenant}: its operation"))
        {
            await using var scope = scopes.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            if (await context.Operations.SingleOrDefaultAsync(row => row.Id == payload.Operation, cancellationToken).ConfigureAwait(false) is { } operation)
            {
                change(operation, clock.GetUtcNow());
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The erasure of tenant {Tenant} found data left after pass {Pass}: {Remnants}.")]
    private static partial void LogRemnants(ILogger logger, TenantId tenant, int pass, string remnants);
}

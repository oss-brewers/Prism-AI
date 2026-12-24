using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Memory;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Lifecycle;

/// <summary>The deletion of a tenant (design 02, section 10; design 09, section 5; TEN-8): an operation in <c>operations</c> that survives a
/// restart. Requested, it marks the tenant <see cref="TenantStatus.Deleting"/>, which starts and resumes no run, and waits for
/// <c>Prism:Agents:Tenancy:DeletionGrace</c>, during which it can be withdrawn. Once due, it is done in parts, each recorded in the operation's
/// progress when it has confirmed, so that a restart goes on from the part that was not done: the tenant's runs are cancelled; the run host
/// erases its records of the tenant (<see cref="IRunHost.EraseTenantAsync"/>, which is where Prism AI Workflow's instance tables are erased by the
/// durable host, WP-4.12); every <see cref="IUserDataEraser"/> erases what it holds for the tenant; Prism Gateway forgets the tenant; the files are
/// deleted; the key provider destroys the tenant's keys (<see cref="ITenantKeyEraser"/>); and last the tenant's rows are deleted table by table,
/// which marks the tenant <see cref="TenantStatus.Deleted"/>, so that a deletion that failed before is still found among the tenants deleting. The
/// operation is complete only when every part has confirmed; one not complete by <c>Prism:Agents:Tenancy:DeletionDeadline</c> is overdue, and
/// is reported so. The audit chain stays, for its own retention.</summary>
internal sealed class TenantDeletion(IServiceProvider services)
{
    /// <summary>The progress entry that keeps the status the tenant had when its deletion was requested, which a withdrawal gives back.</summary>
    public const string PreviousStatus = "previous_status";

    /// <summary>The parts of a deletion, in order.</summary>
    public static readonly IReadOnlyList<string> Parts = ["runs_cancelled", "run_host", "erasers", "gateway", "files", "keys", "rows"];

    private const int Page = 200;

    private readonly ITenantStore _tenants = services.GetRequiredService<ITenantStore>();
    private readonly ITenantDataStore _data = services.GetRequiredService<ITenantDataStore>();
    private readonly TimeProvider _time = services.GetRequiredService<TimeProvider>();
    private readonly TenancyOptions _options = services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Tenancy;
    private readonly ILogger _logger = services.GetService<ILoggerFactory>()?.CreateLogger<TenantDeletion>() ?? (ILogger)NullLogger.Instance;

    /// <summary>Records the deletion and marks the tenant, or returns the deletion already requested.</summary>
    public async ValueTask<OperationRecord> RequestAsync(TenantId tenant, string requestedBy, CancellationToken ct)
    {
        var record = await _tenants.GetAsync(tenant, ct) ?? throw Errors.TenantNotFound(tenant);
        if (await OpenAsync(tenant, ct) is { } open)
        {
            return open;
        }

        if (record.Status == TenantStatus.Deleted)
        {
            throw Errors.Deleting(tenant, "is deleted already");
        }

        var now = _time.GetUtcNow();
        var operation = await _data.CreateOperationAsync(tenant, new NewOperation
        {
            Id = OperationId.New(_time),
            Kind = OperationKind.TenantDeletion,
            RequestedBy = requestedBy,
            RequestedAt = now,
            NotBefore = now + _options.DeletionGrace,
            Deadline = now + _options.DeletionDeadline,
            Progress = new Dictionary<string, string>(StringComparer.Ordinal) { [PreviousStatus] = record.Status.ToString() },
        }, ct);
        await _tenants.SetStatusAsync(tenant, TenantStatus.Deleting, ct);
        return operation;
    }

    /// <summary>Withdraws a deletion whose grace period has not passed, and gives the tenant back its status.</summary>
    public async ValueTask<OperationRecord> WithdrawAsync(TenantId tenant, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (await OpenAsync(tenant, ct) is not { State: OperationState.Pending } open || open.NotBefore is { } due && due <= now)
        {
            throw Errors.Deleting(tenant, "has no deletion that can still be withdrawn: none was requested, or its grace period has passed and it has started");
        }

        if (!await _data.UpdateOperationAsync(tenant, open.Id, OperationState.Pending, new OperationUpdate { State = OperationState.Withdrawn, CompletedAt = now }, ct))
        {
            throw Errors.Deleting(tenant, "has a deletion that started while it was being withdrawn");
        }

        var previous = open.Progress.TryGetValue(PreviousStatus, out var text) && Enum.TryParse<TenantStatus>(text, out var status) && status is TenantStatus.Active or TenantStatus.Suspended
            ? status
            : TenantStatus.Active;
        await _tenants.SetStatusAsync(tenant, previous, ct);
        return open with { State = OperationState.Withdrawn, CompletedAt = now };
    }

    /// <summary>The tenant's deletion that is pending, running or failed, if any.</summary>
    public async ValueTask<OperationRecord?> OpenAsync(TenantId tenant, CancellationToken ct) =>
        (await _data.ListOperationsAsync(tenant, ct)).FirstOrDefault(o => o.Kind == OperationKind.TenantDeletion
            && o.State is OperationState.Pending or OperationState.Running or OperationState.Failed);

    /// <summary>Does every deletion whose grace period has passed, tenant by tenant. A deletion that fails is recorded as failed and taken up again
    /// on the next pass, from the part that was not done.</summary>
    /// <returns>Every open deletion as it stands after the pass, those still in their grace period included.</returns>
    public async ValueTask<IReadOnlyList<OperationRecord>> RunDueAsync(CancellationToken ct)
    {
        var results = new List<OperationRecord>();
        foreach (var tenant in await RetentionService.TenantsAsync(services, "tenant-deletion", TenantStatus.Deleting, ct))
        {
            if (await OpenAsync(tenant.Id, ct) is not { } operation)
            {
                continue;
            }

            if (operation.NotBefore is { } due && due > _time.GetUtcNow())
            {
                results.Add(operation);
                continue;
            }

            results.Add(await ProcessAsync(operation, ct));
        }

        return results;
    }

    /// <summary>Does the parts of one deletion that are not done.</summary>
    public async ValueTask<OperationRecord> ProcessAsync(OperationRecord operation, CancellationToken ct)
    {
        var tenant = operation.Tenant;
        var progress = new Dictionary<string, string>(operation.Progress, StringComparer.Ordinal);
        if (!await _data.UpdateOperationAsync(tenant, operation.Id, operation.State, new OperationUpdate { State = OperationState.Running, Progress = progress }, ct))
        {
            // Another process took it up; it is theirs.
            return await _data.GetOperationAsync(tenant, operation.Id, ct) ?? operation;
        }

        try
        {
            foreach (var part in Parts.Where(p => !progress.ContainsKey(p)))
            {
                progress[part] = await DoAsync(tenant, part, ct);
                await _data.UpdateOperationAsync(tenant, operation.Id, OperationState.Running, new OperationUpdate { State = OperationState.Running, Progress = progress }, ct);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var now = _time.GetUtcNow();
            var error = exception is AgentException agent ? $"{agent.Error.Code}: {agent.Error.Message}" : $"{exception.GetType().Name}: the part failed; the next pass tries it again.";
            await _data.UpdateOperationAsync(tenant, operation.Id, OperationState.Running, new OperationUpdate { State = OperationState.Failed, Progress = progress, Error = error }, ct);
            if (operation.IsOverdue(now))
            {
                _logger.LogError(exception, "The deletion {Operation} of the tenant {Tenant} failed and is past its deadline of {Deadline}.", operation.Id, tenant, operation.Deadline);
            }
            else
            {
                _logger.LogWarning(exception, "A part of the deletion {Operation} of the tenant {Tenant} failed; the next pass tries it again.", operation.Id, tenant);
            }

            return operation with { State = OperationState.Failed, Progress = progress, Error = error };
        }

        var completed = _time.GetUtcNow();
        await _data.UpdateOperationAsync(tenant, operation.Id, OperationState.Running, new OperationUpdate { State = OperationState.Completed, Progress = progress, CompletedAt = completed }, ct);
        await services.GetRequiredService<IAuditWriter>().WriteAsync(tenant, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = "prism-agents",
            Action = AuditActions.TenantDelete,
            TargetKind = "tenant",
            TargetId = tenant.Value,
            Outcome = AuditOutcomes.Succeeded,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["phase"] = "completed", ["operation"] = operation.Id.Value, ["rows"] = progress.GetValueOrDefault("rows", "0") },
            At = completed,
        }, ct);
        if (completed > operation.Deadline)
        {
            _logger.LogWarning("The deletion {Operation} of the tenant {Tenant} completed after its deadline of {Deadline}.", operation.Id, tenant, operation.Deadline);
        }

        return operation with { State = OperationState.Completed, Progress = progress, CompletedAt = completed };
    }

    private async ValueTask<string> DoAsync(TenantId tenant, string part, CancellationToken ct)
    {
        switch (part)
        {
            case "runs_cancelled":
                {
                    var cancelled = 0;
                    if (services.GetService<IRunHost>() is { } host)
                    {
                        foreach (var run in (await new DataEraser(services).AllAsync(tenant, new RunQuery(), ct)).Where(r => !r.IsTerminal))
                        {
                            try
                            {
                                await host.CancelAsync(tenant, run.Id, "The tenant is being deleted.", ct);
                                cancelled++;
                            }
                            catch (Exception exception) when (exception is not OperationCanceledException)
                            {
                                // A run its host no longer holds has nothing to cancel; its record goes with the rows.
                                _logger.LogDebug(exception, "The run {Run} of the tenant {Tenant} could not be cancelled before its deletion.", run.Id, tenant);
                            }
                        }
                    }

                    return Text(cancelled);
                }

            case "run_host":
                if (services.GetService<IRunHost>() is { } runHost)
                {
                    await runHost.EraseTenantAsync(tenant, ct);
                    return runHost.Descriptor.Id;
                }

                return "none";

            case "erasers":
                {
                    var erasers = services.GetServices<IUserDataEraser>().Distinct().ToList();
                    foreach (var eraser in erasers)
                    {
                        await eraser.EraseTenantAsync(tenant, ct);
                    }

                    return Text(erasers.Count);
                }

            case "gateway":
                {
                    var gateway = new GatewayForgetting(services);
                    await gateway.ForgetTenantAsync(tenant, ct);
                    return gateway.Present ? "forgotten" : "none";
                }

            case "files":
                {
                    var files = services.GetRequiredService<IFileStore>();
                    var removed = 0;
                    while ((await files.ListAsync(tenant, new FileQuery { Limit = Page }, ct)).Items is { Count: > 0 } page)
                    {
                        foreach (var file in page)
                        {
                            await files.DeleteAsync(tenant, file.Id, ct);
                            removed++;
                        }
                    }

                    return Text(removed);
                }

            case "rows":
                return (await _data.EraseTenantAsync(tenant, ct)).ToString(CultureInfo.InvariantCulture);

            case "keys":
                {
                    var erasers = services.GetServices<ITenantKeyEraser>().ToList();
                    if (services.GetService<IKeyProvider>() is ITenantKeyEraser provider && !erasers.Contains(provider))
                    {
                        erasers.Add(provider);
                    }

                    foreach (var eraser in erasers)
                    {
                        await eraser.EraseTenantKeysAsync(tenant, ct);
                    }

                    return Text(erasers.Count);
                }

            default:
                throw new InvalidOperationException($"The deletion has no part '{part}'.");
        }
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The errors of a tenant's life.</summary>
internal static class Errors
{
    public static AgentException TenantNotFound(TenantId tenant) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.TenantNotFound, $"The tenant '{tenant}' does not exist."));

    public static AgentException Deleting(TenantId tenant, string why) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.TenantDeleting, $"The tenant '{tenant}' {why}."));
}

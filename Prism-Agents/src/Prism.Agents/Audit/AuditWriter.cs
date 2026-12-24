using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Audit;

/// <summary>The audit writer over the host's <see cref="IAuditStore"/> (design 09, sections 8.1 and 8.2): it names the current trace where the
/// draft names none, and retries a write that fails, <see cref="Attempts"/> times in all, before it throws <c>store.unavailable</c>, so that
/// the action whose record it is does not proceed. A write that failed may have been stored, so a retried action may have two records; none is
/// lost.</summary>
internal sealed class AuditWriter(IAuditStore store, ILogger? logger = null) : IAuditWriter
{
    /// <summary>How many times a write is attempted.</summary>
    public const int Attempts = 3;

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public async ValueTask<AuditRecord> WriteAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Action);
        var draft = record.TraceId is null && Activity.Current is { } activity && activity.TraceId != default
            ? record with { TraceId = activity.TraceId.ToHexString() }
            : record;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await store.AppendAsync(tenant, draft, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (attempt < Attempts)
                {
                    _logger.LogWarning(exception, "The audit record {Action} of the tenant {Tenant} could not be written (attempt {Attempt} of {Attempts}).",
                        draft.Action, tenant, attempt, Attempts);
                    continue;
                }

                _logger.LogError(exception, "The audit record {Action} of the tenant {Tenant} could not be written; the action does not proceed.", draft.Action, tenant);
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.StoreUnavailable,
                    $"The audit record '{draft.Action}' could not be written after {Attempts} attempts, so the action did not proceed."), exception);
            }
        }
    }
}

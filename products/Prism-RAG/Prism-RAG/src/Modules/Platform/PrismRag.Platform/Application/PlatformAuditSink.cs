using PrismRag.Abstractions.Hosting;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Application;

/// <summary>
/// The knowledge side's audit sink over the platform's hash-chained audit log (work package C1.3), until the log leaves
/// for Prism-Agents' store and audit records travel as outbox messages (C3.5).
/// </summary>
/// <param name="log">The audit log.</param>
internal sealed class PlatformAuditSink(IAuditLog log) : IKnowledgeAuditSink
{
    /// <inheritdoc />
    public async ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        await log.AppendAsync(
            new AuditRecord(
                record.Action,
                record.Outcome,
                record.Tenant,
                UserId.TryParse(record.ActorId, out var actor) ? actor : null,
                record.TargetKind,
                record.TargetId,
                record.SourceAddress,
                record.Details),
            cancellationToken).ConfigureAwait(false);
    }
}

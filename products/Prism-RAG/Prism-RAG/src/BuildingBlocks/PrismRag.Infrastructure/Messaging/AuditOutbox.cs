using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Hosting;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Messaging;

/// <summary>
/// Records audit records as outbox messages of kind <c>audit</c> (L09, section 8; C3.5): the dispatcher delivers them to the
/// sink, ordered by tenant, and retries until the sink accepts, so that a sink that is down loses nothing.
/// </summary>
/// <param name="scopes">Makes the scope of the infrastructure's context that writes the message.</param>
/// <param name="clock">The clock of the message's ids.</param>
public sealed class OutboxAuditRecorder(IServiceScopeFactory scopes, TimeProvider clock) : IAuditRecorder
{
    /// <summary>The type of an audit message.</summary>
    public const string MessageType = "prismrag.audit";

    /// <inheritdoc />
    public async ValueTask RecordAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = scope.ServiceProvider.GetRequiredService<InfrastructureDbContext>();
            context.Add(new OutboxMessage(
                new IdFactory(clock).NewGuid(),
                OutboxMessage.AuditKind,
                MessageType,
                destination: null,
                JsonSerializer.Serialize(record, OutboxJson.Options),
                record.Tenant,
                System.Diagnostics.Activity.Current?.Id,
                OrderingKeyOf(record),
                record.At));
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The ordering key of a record: its tenant's, so that a tenant's records reach the sink in order.</summary>
    public static string OrderingKeyOf(KnowledgeAuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return $"audit:{record.Tenant?.ToString() ?? "platform"}";
    }
}

/// <summary>Records audit records straight to the sink, for a host without a database, which has no outbox.</summary>
/// <param name="sink">The sink.</param>
public sealed class DirectAuditRecorder(IKnowledgeAuditSink sink) : IAuditRecorder
{
    /// <inheritdoc />
    public ValueTask RecordAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken) => sink.WriteAsync(record, cancellationToken);
}

/// <summary>
/// The default audit sink (L09, section 8): one structured log record at the level Information, in the category
/// <c>PrismRag.Audit</c>, with every field as a property. A host that keeps an audit store registers its own sink.
/// </summary>
public sealed partial class LoggingAuditSink(ILoggerFactory loggers) : IKnowledgeAuditSink
{
    /// <summary>The category of the records.</summary>
    public const string Category = "PrismRag.Audit";

    private readonly ILogger _logger = loggers.CreateLogger(Category);

    /// <inheritdoc />
    public ValueTask WriteAsync(KnowledgeAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_logger.IsEnabled(LogLevel.Information))
        {
            var tenant = record.Tenant?.ToString();
            var details = JsonSerializer.Serialize(record.Details);
            LogRecord(_logger, record.Action, record.Outcome, tenant, record.ActorKind, record.ActorId, record.TargetKind, record.TargetId, record.At, record.TraceId, details);
        }

        return ValueTask.CompletedTask;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Audit {Action} {Outcome} in {Tenant} by {ActorKind} {ActorId} on {TargetKind} {TargetId} at {At:o} (trace {TraceId}): {Details}")]
    private static partial void LogRecord(ILogger logger, string action, string outcome, string? tenant, string actorKind, string? actorId, string? targetKind, string? targetId, DateTimeOffset at, string? traceId, string details);
}

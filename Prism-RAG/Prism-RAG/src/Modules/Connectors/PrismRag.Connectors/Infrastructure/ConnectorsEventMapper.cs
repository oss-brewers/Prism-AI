using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel.Domain;

namespace PrismRag.Connectors.Infrastructure;

/// <summary>The integration events of the Connectors module: the end of a sync or rebuild becomes <see cref="SyncCompleted"/>.</summary>
internal sealed class ConnectorsEventMapper : IIntegrationEventMapper
{
    public IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent)
    {
        if (domainEvent is SyncRunEnded ended)
        {
            yield return OutgoingEvent.Of(new SyncCompleted(ended.Workspace, ended.DataSource, ended.Link, ended.Dataset, ended.Run, ended.Kind, ended.Status, ended.Counters, ended.Error), ended.Workspace);
        }
    }
}

using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Security;
using PrismRag.Connectors.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Application;

/// <summary>
/// The credentials of an erased tenant's data sources, deleted from the secret store before their rows go (L09, section
/// 9; C6.5): each reference a source keeps. It runs in the tenant's scope, so the sources read are that tenant's.
/// </summary>
internal sealed class ConnectorSecretEraser(ConnectorsDbContext context, ISecretStore secrets) : ITenantDataEraser
{
    public string Name => "connectors.secrets";

    public string Module => "connectors";

    public TenantDataStore Store => TenantDataStore.Secrets;

    public async Task<long> EraseAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var references = await context.DataSources.AsNoTracking().Where(source => source.TenantId == tenant && source.SecretRef != null)
            .Select(source => source.SecretRef!).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var reference in references)
        {
            await secrets.DeleteAsync(new SecretRef(reference), cancellationToken).ConfigureAwait(false);
        }

        return references.Count;
    }
}

/// <summary>
/// The data sources of a tenant's export (NFR-PRIV-004; L09, section 9; C6.5): <c>connectors/sources.json</c> with each
/// source's settings and whether it has a credential, never the credential nor its reference, and
/// <c>connectors/links.json</c> with the links of the sources to datasets.
/// </summary>
internal sealed class ConnectorsExportContributor(ConnectorsDbContext context) : ITenantExportContributor
{
    public string Section => "connectors";

    public async Task<int> ExportAsync(TenantId tenant, ITenantExportWriter writer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        var sources = await context.DataSources.AsNoTracking().Where(source => source.TenantId == tenant).OrderBy(source => source.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var links = await context.Links.AsNoTracking().Where(link => link.TenantId == tenant).OrderBy(link => link.CreatedAt).ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = await context.SourceItems.AsNoTracking().Where(item => item.TenantId == tenant).GroupBy(item => item.LinkId)
            .Select(group => new { Link = group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Link, group => group.Count, cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonAsync("connectors/sources.json", sources.Select(source => source.ToDto()).ToList(), cancellationToken).ConfigureAwait(false);
        await writer.WriteJsonAsync("connectors/links.json", links.Select(link => link.ToDto(items.GetValueOrDefault(link.Id))).ToList(), cancellationToken).ConfigureAwait(false);
        return sources.Count + links.Count;
    }
}

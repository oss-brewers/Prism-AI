using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Security;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Resilience;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using Gateway = Prism.Gateway.Hosting;

namespace PrismRag.Infrastructure.Models;

/// <summary>Prism Gateway reads a connection's credential through Prism-RAG's secret store (C2.2): a reference names a stored secret.</summary>
/// <param name="store">The secret store.</param>
public sealed class SecretStoreProvider(ISecretStore store) : Gateway.ISecretProvider
{
    /// <inheritdoc />
    public async ValueTask<Gateway.SecretValue> GetAsync(Gateway.SecretReference reference, string? tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new Gateway.SecretValue(await store.RevealAsync(new SecretRef(reference.Name), ct).ConfigureAwait(false));
    }
}

/// <summary>
/// Prism Gateway's endpoints pass Prism-RAG's outbound guard (C2.2): a tenant's own model endpoint that resolves to a
/// private, loopback, link-local or metadata address is refused, unless the deployment allows private networks or the host.
/// </summary>
/// <param name="options">The outbound limits.</param>
public sealed class OutboundEndpointGuard(IOptions<OutboundHttpOptions> options) : Gateway.IEndpointGuard
{
    /// <inheritdoc />
    public async ValueTask<Gateway.EndpointVerdict> CheckEndpointAsync(string tenant, Uri endpoint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var addresses = IPAddress.TryParse(endpoint.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(endpoint.Host, ct).ConfigureAwait(false);
        foreach (var address in addresses)
        {
            if (CheckAddress(tenant, endpoint, address) is { Allowed: false } refused)
            {
                return refused;
            }
        }

        return addresses.Length == 0 ? Gateway.EndpointVerdict.Deny($"The host {endpoint.Host} resolves to no address.") : new Gateway.EndpointVerdict(true, null);
    }

    /// <inheritdoc />
    public Gateway.EndpointVerdict CheckAddress(string tenant, Uri endpoint, IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(address);
        var value = options.Value;
        return !SsrfGuard.IsPrivate(address) || value.AllowPrivateNetworks || value.AllowedHosts.Any(host => string.Equals(host, endpoint.Host, StringComparison.OrdinalIgnoreCase))
            ? new Gateway.EndpointVerdict(true, null)
            : Gateway.EndpointVerdict.Deny($"The endpoint {endpoint.Host} is at a private address, which {OutboundHttpOptions.Section} does not allow.");
    }
}

/// <summary>Prism Gateway redacts what it sends and logs with Prism-RAG's redactors, each in turn (C2.2).</summary>
/// <param name="redactors">Prism-RAG's redactors.</param>
public sealed class GatewayRedactor(IEnumerable<IRedactor> redactors) : Gateway.IRedactor
{
    /// <inheritdoc />
    public string Redact(string text, Gateway.RedactionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var purpose = context.Purpose == Gateway.RedactionPurpose.ModelCall ? RedactionPurpose.ModelCall : RedactionPurpose.Logging;
        var workspace = WorkspaceId.TryParse(context.Tenant, out var tenant) ? tenant : (WorkspaceId?)null;
        var redaction = new RedactionContext(purpose, workspace);
        return redactors.Aggregate(text, (current, redactor) => redactor.Redact(current, redaction));
    }
}

/// <summary>
/// Prism Gateway's management operations for a tenant are granted to a caller of that tenant who holds
/// <see cref="KnowledgeAdmin"/> (C2.2); the operations over every tenant are granted to no one through Prism-RAG. Until the
/// Access module's permissions arrive (C3.4), <c>knowledge.admin</c> is held by the tenant's owners and administrators.
/// The gateway's host interfaces are singletons, so the decision reads the caller's claims, not the request's scope.
/// </summary>
public sealed class KnowledgeGatewayAuthorizer : Gateway.IGatewayAuthorizer
{
    /// <summary>The permission that grants the gateway's management of the caller's tenant.</summary>
    public const string KnowledgeAdmin = "knowledge.admin";

    private static readonly string[] _allTenants = ["gateway.usage.read_all_tenants", "gateway.tenants.delete"];

    /// <inheritdoc />
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, string? tenant, string permission, Gateway.GatewayResource? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var granted = tenant is not null
            && !_allTenants.Contains(permission, StringComparer.Ordinal)
            && string.Equals(caller.FindFirst(PrismRagClaimTypes.Workspace)?.Value, tenant, StringComparison.Ordinal)
            && HoldsKnowledgeAdmin(caller);
        return ValueTask.FromResult(granted);
    }

    /// <summary>Whether the caller holds <see cref="KnowledgeAdmin"/>: its own claim, or the role owner or admin of its tenant.</summary>
    public static bool HoldsKnowledgeAdmin(ClaimsPrincipal caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return caller.HasClaim(PrismRagClaimTypes.Scope, KnowledgeAdmin)
            || (WorkspaceRoles.TryParse(caller.FindFirst(PrismRagClaimTypes.WorkspaceRole)?.Value, out var role) && role >= WorkspaceRole.Admin);
    }
}

/// <summary>Prism Gateway's audit records go to Prism-RAG's audit trail (C2.2), and through the outbox to its sink (C3.5).</summary>
/// <param name="sink">The audit trail.</param>
public sealed class GatewayAuditToSink(IAuditRecorder sink) : Gateway.IGatewayAuditSink
{
    /// <inheritdoc />
    public ValueTask WriteAsync(Gateway.GatewayAuditRecord record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var tenant = WorkspaceId.TryParse(record.Tenant, out var workspace) ? workspace : (WorkspaceId?)null;
        return sink.RecordAsync(new KnowledgeAuditRecord(tenant, record.ActorKind, record.ActorId, record.Action, record.TargetKind, record.TargetId, record.Outcome, record.At)
        {
            TraceId = record.TraceId,
            RunId = record.RunId,
        }, ct);
    }
}

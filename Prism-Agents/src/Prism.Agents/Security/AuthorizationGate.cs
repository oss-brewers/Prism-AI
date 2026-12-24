using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>Asks the host's <see cref="IPermissionAuthorizer"/> before an operation acts (design 09, section 6; SEC-10). A refusal throws
/// <see cref="PermissionDeniedException"/> and is audited as <c>authorization.refused</c> in the tenant's chain, with the caller, the
/// permission and the target (SEC-7); the refusal stands when the record cannot be written. An authorizer that throws refuses (design 09,
/// section 10). The refusal's message names the permission and nothing of the resource.</summary>
/// <remarks>WP-1.13 built the gate for <see cref="IRunReader"/> and <see cref="IRunControl"/>; WP-3.6 put <c>ITenantAdministration</c>, the
/// audit reader, the session rule and the reads across tenants behind it, gave the authorizer a time limit, and holds every public operation
/// to its permission by the committed authorisation matrix.</remarks>
internal sealed class AuthorizationGate(IPermissionAuthorizer authorizer, IAuditStore audit, TimeProvider time, ILogger? logger = null)
{
    /// <summary>The action of the audit record of a refusal.</summary>
    public const string RefusedAction = "authorization.refused";

    /// <summary>How long the authorizer has to decide before the gate refuses (design 09, section 10): ten seconds.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>How long the authorizer has to decide; an authorizer that has not answered by then refuses, whether or not it heeds the
    /// cancellation it is given.</summary>
    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>Whether the caller holds the permission; false when the authorizer throws.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="permission">The permission.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="ct">Cancels the decision.</param>
    /// <returns>Whether it is granted.</returns>
    public async ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        using var limit = new CancellationTokenSource(Timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            return await authorizer.IsGrantedAsync(caller, tenant, permission, resource, linked.Token).AsTask().WaitAsync(Timeout, time, ct);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("The authorizer did not decide {Permission} in the tenant {Tenant} within {Timeout}; the operation is refused.", permission, tenant, Timeout);
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The authorizer failed on {Permission} in the tenant {Tenant}; the operation is refused.", permission, tenant);
            return false;
        }
    }

    /// <summary>Demands the permission: returns when it is granted, and audits and throws when it is not.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="permission">The permission.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="ct">Cancels the decision.</param>
    /// <returns>A task that completes when the permission is granted.</returns>
    /// <exception cref="PermissionDeniedException">It is not.</exception>
    public async ValueTask DemandAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        if (await IsGrantedAsync(caller, tenant, permission, resource, ct))
        {
            return;
        }

        var refusal = new PermissionDeniedException(permission, $"The caller lacks the permission '{permission}' for this operation.");
        try
        {
            await audit.AppendAsync(tenant, new AuditRecordDraft
            {
                ActorKind = "user",
                ActorId = TenantAdministration.Actor(caller),
                Action = RefusedAction,
                TargetKind = resource?.Kind ?? "tenant",
                TargetId = resource?.Id ?? tenant.Value,
                Outcome = "denied",
                Run = resource is { Kind: "run" } run ? new RunId(run.Id) : null,
                Details = new Dictionary<string, string> { ["permission"] = permission },
                At = time.GetUtcNow(),
            }, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(exception, "The refusal of {Permission} in the tenant {Tenant} could not be audited.", permission, tenant);
            throw new PermissionDeniedException(permission, refusal.Message + " Its audit record could not be written.");
        }

        throw refusal;
    }
}

/// <summary>The authorizer that Prism-Agents registers when the host registers none: it grants nothing (design 09, section 6).</summary>
internal sealed class DenyAllAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(false);
}

/// <summary>The authorizer of <c>AuthorizeAllForDevelopment()</c>: it grants everything, and the host refuses to start with it outside the
/// development environment (design 09, section 6).</summary>
internal sealed class AllowAllForDevelopmentAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(true);
}

/// <summary>The gate as <see cref="IPermissionGate"/>, for an adapter that serves callers itself (the server package, WP-8.4): the same authorizer,
/// time limit and audit of a refusal as the library's own services.</summary>
internal sealed class PermissionGate(AuthorizationGate gate) : IPermissionGate
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        gate.IsGrantedAsync(caller, tenant, permission, resource, ct);

    public ValueTask DemandAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        gate.DemandAsync(caller, tenant, permission, resource, ct);
}

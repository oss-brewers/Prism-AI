using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Management;

/// <summary>What the reader and the controls do first for every caller (design 04, section 11): resolve the tenant from the caller, find the run
/// in that tenant alone, and only then check the permission, so that a run of another tenant is not found whatever the caller may do, and the
/// answer is the same as for a run that never existed (TEN-3).</summary>
internal sealed class CallerAccess(ITenantResolver resolver, IRunStore runs, AuthorizationGate gate, IServiceProvider services)
{
    public AuthorizationGate Gate => gate;

    /// <summary>The container's services.</summary>
    public IServiceProvider Services => services;

    /// <summary>The access of a container's services.</summary>
    public static CallerAccess Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var gate = new AuthorizationGate(services.GetRequiredService<IPermissionAuthorizer>(), services.GetRequiredService<IAuditStore>(),
            services.GetRequiredService<TimeProvider>(), services.GetService<ILoggerFactory>()?.CreateLogger<AuthorizationGate>());
        return new CallerAccess(services.GetRequiredService<ITenantResolver>(), services.GetRequiredService<IRunStore>(), gate, services);
    }

    /// <summary>The caller's tenant.</summary>
    /// <exception cref="AgentException"><c>tenant.unresolved</c>.</exception>
    public async ValueTask<TenantId> TenantAsync(ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return await resolver.ResolveAsync(new TenantResolutionContext(caller, services), ct)
            ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.TenantUnresolved, "The tenant of the caller could not be resolved."));
    }

    /// <summary>The run in the caller's tenant, or null; no permission is checked.</summary>
    public async ValueTask<(TenantId Tenant, RunRecord? Run)> FindAsync(ClaimsPrincipal caller, RunId run, CancellationToken ct)
    {
        var tenant = await TenantAsync(caller, ct);
        return (tenant, await runs.GetAsync(tenant, run, ct));
    }

    /// <summary>The run in the caller's tenant, with the permission demanded.</summary>
    /// <exception cref="AgentException"><c>run.not_found</c>.</exception>
    /// <exception cref="PermissionDeniedException">The permission is not granted.</exception>
    public async ValueTask<RunRecord> DemandAsync(ClaimsPrincipal caller, RunId run, string permission, CancellationToken ct)
    {
        var (tenant, record) = await FindAsync(caller, run, ct);
        if (record is null)
        {
            throw NotFound(run);
        }

        await gate.DemandAsync(caller, tenant, permission, ResourceRef.Run(run), ct);
        return record;
    }

    /// <summary>The refusal for a run the caller's tenant does not have; it names nothing but the run asked for.</summary>
    public static AgentException NotFound(RunId run) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"There is no run '{run}'."));
}

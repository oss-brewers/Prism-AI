using System.Globalization;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Management;

/// <summary>The authorisation service that alone issues a <see cref="ManagementScope"/> (design 09, sections 4 to 6; TEN-14): it asks for
/// <c>runs.read_all_tenants</c> in the system scope (<see cref="TenantId.System"/>), so that no grant within a tenant reaches it, writes the
/// audit record of the use in the system chain, and only then issues the scope and reads through <see cref="IManagementReader"/>. Nothing on
/// the run path reaches it: the runner, the stepper and the run hosts take no scope and make none.</summary>
internal sealed class ManagementAccess(AuthorizationGate gate, IAuditWriter writer, IManagementReader? reader, TimeProvider time) : ManagementScopeIssuer
{
    // The scopes of background services this process opened, by the container's audit writer, so that each is audited once per process.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IAuditWriter, System.Collections.Concurrent.ConcurrentDictionary<string, ManagementScope>> ServiceScopes = [];

    /// <summary>The kind of target of the audit record of a read across tenants.</summary>
    public const string QueryTarget = "management_query";

    /// <summary>The access of a container's services.</summary>
    public static ManagementAccess Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return new ManagementAccess(CallerAccess.Of(services).Gate, services.GetRequiredService<IAuditWriter>(), services.GetService<IManagementReader>(),
            services.GetRequiredService<TimeProvider>());
    }

    /// <summary>Runs of every tenant, after the grant.</summary>
    public async ValueTask<Page<RunRecord>> ListRunsAsync(ClaimsPrincipal caller, ManagementRunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > Page<RunRecord>.MaxSize)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.Limit, $"A page holds from 1 to {Page<RunRecord>.MaxSize} runs.");
        }

        var scope = await GrantAsync(caller, "runs", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["tenant"] = query.Tenant?.Value ?? "*",
            ["status"] = query.Status?.ToString() ?? "*",
            ["agent"] = query.Agent ?? "*",
            ["limit"] = query.Limit.ToString(CultureInfo.InvariantCulture),
        }, ct);
        var page = await Reader().ListRunsAsync(scope, query, ct);
        return page with { Items = [.. page.Items.Select(RunContent.Strip)] };
    }

    /// <summary>The tenants of the deployment, after the grant.</summary>
    public async ValueTask<Page<TenantRecord>> ListTenantsAsync(ClaimsPrincipal caller, TenantQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > Page<TenantRecord>.MaxSize)
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.Limit, $"A page holds from 1 to {Page<TenantRecord>.MaxSize} tenants.");
        }

        var scope = await GrantAsync(caller, "tenants", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["status"] = query.Status?.ToString() ?? "*",
            ["limit"] = query.Limit.ToString(CultureInfo.InvariantCulture),
        }, ct);
        return await Reader().ListTenantsAsync(scope, query, ct);
    }

    /// <summary>The scope of one of the framework's own background services (design 09, section 5; TEN-14): the start sweep, retention and the
    /// deletion of tenants find their work across tenants with it, and then do that work tenant by tenant, in each tenant's own scope. No caller
    /// reaches this member. A process writes one audit record in the system chain when it first opens a service's scope.</summary>
    /// <param name="service">The service, such as <c>retention</c>.</param>
    /// <param name="ct">Cancels the record.</param>
    /// <returns>The scope.</returns>
    public async ValueTask<ManagementScope> ForServiceAsync(string service, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        var opened = ServiceScopes.GetOrCreateValue(writer);
        if (opened.TryGetValue(service, out var scope))
        {
            return scope;
        }

        var record = await writer.WriteAsync(TenantId.System, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.System,
            ActorId = service,
            Action = AuditActions.RunsReadAllTenants,
            TargetKind = QueryTarget,
            TargetId = service,
            Outcome = AuditOutcomes.Succeeded,
            Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["scope"] = "system", ["process"] = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) },
            At = time.GetUtcNow(),
        }, ct);
        return opened.GetOrAdd(service, Issue(service, "system", record.Id));
    }

    /// <summary>The reader across tenants, for a background service that holds a scope.</summary>
    public IManagementReader ServiceReader => Reader();

    /// <summary>Demands the permission in the system scope, audits the use in the system chain, and issues the scope.</summary>
    private async ValueTask<ManagementScope> GrantAsync(ClaimsPrincipal caller, string what, Dictionary<string, string> details, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        await gate.DemandAsync(caller, TenantId.System, Permissions.RunsReadAllTenants, null, ct);
        var actor = TenantAdministration.Actor(caller);
        var record = await writer.WriteAsync(TenantId.System, new AuditRecordDraft
        {
            ActorKind = AuditActorKinds.User,
            ActorId = actor,
            Action = AuditActions.RunsReadAllTenants,
            TargetKind = QueryTarget,
            TargetId = what,
            Outcome = AuditOutcomes.Succeeded,
            Details = details,
            At = time.GetUtcNow(),
        }, ct);
        return Issue(actor, Permissions.RunsReadAllTenants, record.Id);
    }

    private IManagementReader Reader() => reader ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
        "No IManagementReader is registered: the stores in use cannot read across tenants."));
}

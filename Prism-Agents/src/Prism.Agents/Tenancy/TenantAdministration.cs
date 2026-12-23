using System.Security.Claims;
using Prism.Agents.Storage;

namespace Prism.Agents.Tenancy;

/// <summary>Creates tenants and changes their settings (design 09, sections 2 and 5). A write is checked against the deployment by the
/// narrowing rule, versioned by the store with who wrote it and when, and audited with the names of the fields that changed.</summary>
/// <remarks>The permission check of each member (<c>tenants.manage</c>, <c>settings.read</c>, <c>settings.write</c>) joins with the
/// authorisation gate of WP-3.6. The audit record follows the store's write; the PostgreSQL stores of WP-3.8 can put both in one transaction.</remarks>
internal sealed class TenantAdministration(ITenantStore tenants, IAuditStore audit, TenantSettingsProvider effective, TimeProvider time) : ITenantAdministration
{
    public async ValueTask<TenantRecord> CreateAsync(ClaimsPrincipal caller, TenantId tenant, NewTenant values, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(values);
        Refuse(tenant);
        if (await tenants.GetAsync(tenant, ct) is { } existing)
        {
            return existing;
        }

        var record = await tenants.CreateAsync(tenant, values, ct);
        await audit.AppendAsync(tenant, Draft(caller, "tenant.create", tenant), ct);
        return record;
    }

    public ValueTask<TenantSettingsVersion?> ReadSettingsAsync(ClaimsPrincipal caller, TenantId tenant, int? version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        Refuse(tenant);
        return tenants.ReadSettingsAsync(tenant, version, ct);
    }

    public async ValueTask<TenantSettingsVersion> UpdateSettingsAsync(ClaimsPrincipal caller, TenantId tenant, TenantSettings settings, int expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(settings);
        Refuse(tenant);
        var problems = SettingsNarrowing.Check(settings, effective.Deployment);
        if (problems.Count > 0)
        {
            var code = problems.Any(p => p.Code == AgentErrorCodes.SettingsExceedsDeployment) ? AgentErrorCodes.SettingsExceedsDeployment : problems[0].Code;
            throw new AgentException(AgentErrorCatalogue.Create(code,
                $"The settings of the tenant '{tenant}' were not written: {string.Join(' ', problems.Select(p => p.ToString()))}",
                metadata: new Dictionary<string, object?> { ["fields"] = problems.Select(p => p.Setting).ToArray() }));
        }

        if (await tenants.GetAsync(tenant, ct) is null)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.ConfigurationInvalid,
                $"The tenant '{tenant}' does not exist. Create it with CreateAsync before writing its settings."));
        }

        var before = expectedVersion > 0 ? await tenants.ReadSettingsAsync(tenant, expectedVersion, ct) : null;
        var written = await tenants.WriteSettingsAsync(tenant, settings, expectedVersion, Actor(caller), ct);
        var changed = SettingsNarrowing.ChangedFields(before?.Settings, settings);
        await audit.AppendAsync(tenant, Draft(caller, "settings.change", tenant) with
        {
            Details = new Dictionary<string, string>
            {
                ["fields"] = string.Join(',', changed),
                ["version"] = written.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
        }, ct);
        return written;
    }

    /// <summary>Who a caller is, as an audit record and a settings version name it: the subject, the name identifier, or the name.</summary>
    internal static string Actor(ClaimsPrincipal? caller) =>
        caller?.FindFirst("sub")?.Value ?? caller?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? caller?.Identity?.Name ?? "anonymous";

    private AuditRecordDraft Draft(ClaimsPrincipal caller, string action, TenantId tenant) => new()
    {
        ActorKind = "user",
        ActorId = Actor(caller),
        Action = action,
        TargetKind = "tenant",
        TargetId = tenant.Value,
        Outcome = "succeeded",
        At = time.GetUtcNow(),
    };

    private static void Refuse(TenantId tenant)
    {
        if (tenant == TenantId.System || string.IsNullOrEmpty(tenant.Value))
        {
            throw new ArgumentException("The tenant is reserved or empty; administration acts on a tenant of the host.", nameof(tenant));
        }
    }
}

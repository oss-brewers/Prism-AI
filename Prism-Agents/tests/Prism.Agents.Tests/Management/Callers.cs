using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.Tests.Management;

/// <summary>What the tests of WP-1.13 share: callers that carry their tenant and their permissions as claims, an authorizer that grants what
/// a caller's claims list and counts what it is asked, and the host's audit records.</summary>
internal static class Callers
{
    public const string OtherTenant = "other-tenant";

    /// <summary>A caller of the host's tenant (<c>default</c>) with the permissions given.</summary>
    public static ClaimsPrincipal With(params string[] permissions) => Of(TenantId.Default.Value, permissions);

    /// <summary>A caller of a tenant with the permissions given, who holds the group <c>support-leads</c>, which the tests' approval rules name.</summary>
    public static ClaimsPrincipal Of(string tenant, params string[] permissions) =>
        new(new ClaimsIdentity([new Claim("sub", "user:ana"), new Claim("tenant", tenant), new Claim(ClaimTypes.Role, "support-leads"), .. permissions.Select(p => new Claim("permission", p))], "test"));

    /// <summary>Every permission of the reader and the controls.</summary>
    public static ClaimsPrincipal Operator => With(Permissions.RunsRead, Permissions.RunsReadContent, Permissions.RunsCancel, Permissions.RunsSuspend,
        Permissions.RunsAnswer, Permissions.ApprovalsDecide);

    /// <summary>Registers <see cref="ClaimsAuthorizer"/> and a tenant resolver that reads the claim <c>tenant</c>, and the host's tenant for a
    /// call without a caller (the runner's own starts).</summary>
    public static AgentTestHost.Builder Authorizing(this AgentTestHost.Builder builder, ClaimsAuthorizer? authorizer = null) =>
        builder.WithServices(s =>
        {
            s.AddSingleton<IPermissionAuthorizer>(authorizer ?? new ClaimsAuthorizer());
            s.Replace(ServiceDescriptor.Singleton(TenantResolvers.From(c => c.Caller?.FindFirst("tenant")?.Value is { } t ? new TenantId(t) : TenantId.Default)));
        });

    public static IRunReader Reader(this AgentTestHost host) => host.Services.GetRequiredService<IRunReader>();

    public static IRunControl Control(this AgentTestHost host) => host.Services.GetRequiredService<IRunControl>();

    public static async Task<List<AuditRecord>> AuditAsync(this AgentTestHost host, string tenant = "default")
    {
        var records = new List<AuditRecord>();
        await foreach (var record in host.Services.GetRequiredService<IAuditStore>().ReadAsync(new TenantId(tenant), AuditRange.All, TestContext.Current.CancellationToken))
        {
            records.Add(record);
        }

        return records;
    }

    /// <summary>Creates a run in a tenant directly in the run store, as another tenant's start would.</summary>
    public static async Task<RunRecord> CreateRunAsync(this AgentTestHost host, string tenant, SessionId? session = null)
    {
        var id = RunId.New(TimeProvider.System);
        var admission = await host.Services.GetRequiredService<IRunStore>().CreateAsync(new TenantId(tenant), new NewRun
        {
            Id = id,
            Session = session ?? SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = host.Time.GetUtcNow() },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "hash",
            Limits = RunLimits.Default,
            CreatedAt = host.Time.GetUtcNow(),
        }, TestContext.Current.CancellationToken);
        return admission.Run!;
    }
}

/// <summary>Grants a caller the permissions its claims <c>permission</c> list; records each question; can be made to throw.</summary>
internal sealed class ClaimsAuthorizer : IPermissionAuthorizer
{
    public ConcurrentQueue<(string Permission, ResourceRef? Resource)> Asked { get; } = new();

    public bool Throws { get; set; }

    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct)
    {
        Asked.Enqueue((permission, resource));
        if (Throws)
        {
            throw new InvalidOperationException("The authorizer's store is down.");
        }

        return ValueTask.FromResult(caller.FindAll("permission").Any(c => c.Value == permission)
            && string.Equals(caller.FindFirst("tenant")?.Value, tenant.Value, StringComparison.Ordinal));
    }
}

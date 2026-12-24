using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Lifecycle;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli;

/// <summary>What the tool does to a database, behind a seam so that the commands' parsing and output are tested without one.</summary>
internal interface ICliDatabase
{
    Task<IReadOnlyList<MigrationScript>> PendingAsync(string ownerConnection, bool allowInsecureTransport, CancellationToken ct);

    Task<MigrationResult> MigrateAsync(string ownerConnection, DateTimeOffset now, int? upTo, bool allowInsecureTransport, CancellationToken ct);

    /// <summary>Verifies a tenant's chain, and audits the verification in it as <c>audit.verify</c>.</summary>
    Task<AuditVerification> VerifyAsync(string connection, bool allowInsecureTransport, TenantId tenant, AuditRange range, TimeProvider time, CancellationToken ct);

    /// <summary>Exports a range of a tenant's chain, and audits the export in it as <c>audit.export</c>.</summary>
    Task<AuditExportSummary> ExportAsync(string connection, bool allowInsecureTransport, TenantId tenant, AuditRange range, Stream destination, TimeProvider time,
        CancellationToken ct);

    Task<AuditPurgeSummary> PurgeAsync(string ownerConnection, DateTimeOffset before, TenantId? tenant, bool allowInsecureTransport, CancellationToken ct);

    /// <summary>The agent versions the stores have seen, with their runs in flight, across tenants, under the owner's connection (WP-8.5).</summary>
    Task<IReadOnlyList<AgentVersionInFlight>> AgentVersionsAsync(string ownerConnection, bool allowInsecureTransport, CancellationToken ct);

    /// <summary>Runs the retention service once over the stores' own connection (WP-3.10): every tenant under the deployment's lock, found through the
    /// management role's connection (WP-9.4, R-25), or one.</summary>
    Task<RetentionResult> PurgeRetentionAsync(string connection, string? managementConnection, bool allowInsecureTransport, RetentionOptions retention, TenantId? tenant,
        TimeProvider time, CancellationToken ct);
}

/// <summary>The tool's database: the migration runner and the purge under the owner's connection, the audit store over the stores' own
/// connection. The tool is an actor of kind <c>service</c> in the records it writes.</summary>
internal sealed class PostgreSqlCliDatabase : ICliDatabase
{
    /// <summary>The actor the tool's audit records name.</summary>
    public const string Actor = "prism-agents-cli";

    public Task<IReadOnlyList<MigrationScript>> PendingAsync(string ownerConnection, bool allowInsecureTransport, CancellationToken ct) =>
        MigrationRunner.PendingAsync(ownerConnection, allowInsecureTransport, ct);

    public Task<MigrationResult> MigrateAsync(string ownerConnection, DateTimeOffset now, int? upTo, bool allowInsecureTransport, CancellationToken ct) =>
        MigrationRunner.MigrateAsync(ownerConnection, now, upTo, allowInsecureTransport, ct);

    public async Task<AuditVerification> VerifyAsync(string connection, bool allowInsecureTransport, TenantId tenant, AuditRange range, TimeProvider time,
        CancellationToken ct)
    {
        await using var stores = Stores(connection, allowInsecureTransport, time);
        var result = await stores.Audit.VerifyAsync(tenant, range, ct);
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["checked"] = Text(result.Checked) };
        if (result.FirstBrokenSequence is { } broken)
        {
            details["first_broken_sequence"] = Text(broken);
        }

        await stores.Audit.AppendAsync(tenant, Draft(AuditActions.AuditVerify, range, result.Intact ? AuditOutcomes.Succeeded : AuditOutcomes.Failed, details, time), ct);
        return result;
    }

    public async Task<AuditExportSummary> ExportAsync(string connection, bool allowInsecureTransport, TenantId tenant, AuditRange range, Stream destination,
        TimeProvider time, CancellationToken ct)
    {
        await using var stores = Stores(connection, allowInsecureTransport, time);
        var summary = await AuditExport.WriteAsync(stores.Audit, tenant, range, destination, time, ct);
        await stores.Audit.AppendAsync(tenant, Draft(AuditActions.AuditExport, range, AuditOutcomes.Succeeded, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["records"] = Text(summary.Records),
            ["anchor_sequence"] = Text(summary.AnchorSequence),
            ["last_sequence"] = Text(summary.LastSequence),
            ["digest"] = summary.Digest,
        }, time), ct);
        return summary;
    }

    public Task<AuditPurgeSummary> PurgeAsync(string ownerConnection, DateTimeOffset before, TenantId? tenant, bool allowInsecureTransport, CancellationToken ct) =>
        PostgreSqlAuditMaintenance.PurgeAsync(ownerConnection, before, tenant, allowInsecureTransport, ct);

    public Task<IReadOnlyList<AgentVersionInFlight>> AgentVersionsAsync(string ownerConnection, bool allowInsecureTransport, CancellationToken ct) =>
        PostgreSqlAgentVersionReport.ListAsync(ownerConnection, allowInsecureTransport, ct);

    public async Task<RetentionResult> PurgeRetentionAsync(string connection, string? managementConnection, bool allowInsecureTransport, RetentionOptions retention, TenantId? tenant,
        TimeProvider time, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(retention);
        var services = new ServiceCollection();
        services.AddSingleton(time);
        services.AddPrismAgents(o =>
        {
            o.Retention.Runs = retention.Runs;
            o.Retention.UnfinishedFiles = retention.UnfinishedFiles;
        }).AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = connection;
            o.ManagementConnectionString = managementConnection;
            o.AllowInsecureTransport = allowInsecureTransport;
        });
        await using var provider = services.BuildServiceProvider();
        var service = RetentionService.Create(provider);
        return tenant is { } one ? await service.PurgeTenantAsync(one, ct) : await service.PurgeAsync(ct);
    }

    /// <summary>The target of a range in a record: <c>&lt;from&gt;..&lt;to&gt;</c>, with <c>end</c> for an open range, as the audit reader writes it.</summary>
    public static string Target(AuditRange range) => $"{Text(range.FromSequence)}..{(range.ToSequence is { } to ? Text(to) : "end")}";

    private static PostgreSqlStores Stores(string connection, bool allowInsecureTransport, TimeProvider time) =>
        PostgreSqlStores.Create(connection, time, o => o.AllowInsecureTransport = allowInsecureTransport);

    private static AuditRecordDraft Draft(string action, AuditRange range, string outcome, Dictionary<string, string> details, TimeProvider time) => new()
    {
        ActorKind = AuditActorKinds.Service,
        ActorId = Actor,
        Action = action,
        TargetKind = "audit_range",
        TargetId = Target(range),
        Outcome = outcome,
        Details = details,
        At = time.GetUtcNow(),
    };

    private static string Text(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

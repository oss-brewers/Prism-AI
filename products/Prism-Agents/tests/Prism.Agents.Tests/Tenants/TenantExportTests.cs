using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.Audit;
using Prism.Agents.Lifecycle;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tests.Management;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.10, <c>TenantExportTests</c> (design 02, section 10; design 09, section 5; TEN-9), on the in-memory stores: the archive holds
/// every kind of data, with a manifest that states its format; content is in it decrypted and redacted as stored; it needs
/// <c>tenants.export</c> and is audited; it contains nothing of another tenant.</summary>
[Trait("Category", "Component")]
public sealed class TenantExportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_archive_holds_every_kind_of_data_and_nothing_of_another_tenant()
    {
        await using var rig = await LifecycleRig.CreateAsync();
        var acme = await rig.TenantAsync("acme");
        var globex = await rig.TenantAsync("globex");
        var caller = LifecycleRig.Caller(acme);
        await rig.Admin.UpdateSettingsAsync(caller, acme, new TenantSettings { CaptureContent = false, Retention = new RetentionSettings { Runs = TimeSpan.FromDays(30) } }, 0, Ct);
        await rig.Admin.UpdateQuotasAsync(caller, acme, [new QuotaLimit(QuotaKind.ConcurrentRuns, 4)], Ct);
        var run = await rig.RunAsync(acme, "acme-order-42");
        await rig.FileAsync(acme, run.Id, content: "acme-invoice-content");
        var foreign = await rig.RunAsync(globex, "globex-secret-order");
        await rig.FileAsync(globex, foreign.Id, content: "globex-invoice-content");
        using var archive = new MemoryStream();

        var id = await rig.Admin.ExportAsync(caller, acme, archive, Ct);

        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        names.Should().Contain(["manifest.json", "tenant.ndjson", "settings.ndjson", "quotas.ndjson", "sessions.ndjson", "messages.ndjson", "runs.ndjson",
            "steps.ndjson", "context_items.ndjson", "events.ndjson", "files.ndjson", "operations.ndjson", "audit.ndjson"]);
        names.Should().Contain(n => n.StartsWith("files/", StringComparison.Ordinal));
        var manifest = JsonNode.Parse(Read(zip, "manifest.json"))!;
        ((string?)manifest["format"], (int?)manifest["version"], (string?)manifest["tenant"]).Should().Be((TenantExporter.Format, TenantExporter.FormatVersion, "acme"));
        ((long?)manifest["files"]!["runs.ndjson"], (long?)manifest["files"]!["settings.ndjson"]).Should().Be((1L, 1L));
        Read(zip, "messages.ndjson").Should().Contain("acme-order-42", "content is exported decrypted");
        Read(zip, "runs.ndjson").Should().Contain(run.Id.Value);
        Read(zip, zip.Entries.First(e => e.FullName.StartsWith("files/", StringComparison.Ordinal)).FullName).Should().Be("acme-invoice-content");
        var everything = string.Concat(zip.Entries.Select(e => Read(zip, e.FullName)));
        everything.Should().NotContain("globex", "nothing of another tenant is in the archive").And.NotContain(foreign.Id.Value);
        await using (var audit = zip.GetEntry("audit.ndjson")!.Open())
        {
            (await AuditExport.VerifyAsync(audit, Ct)).Intact.Should().BeTrue("the audit part is an export that verifies by itself");
        }

        (await rig.Data.GetOperationAsync(acme, id, Ct))!.State.Should().Be(OperationState.Completed);
        var record = (await rig.AuditOfAsync(acme)).Single(r => r.Action == AuditActions.TenantExport);
        (record.Details["operation"], record.ActorId).Should().Be((id.Value, "user:ana"));
    }

    [Fact]
    public async Task An_export_needs_its_permission_and_a_refusal_writes_nothing()
    {
        await using var rig = await LifecycleRig.CreateAsync(authorizer: new ClaimsAuthorizer());
        var acme = await rig.TenantAsync("acme");
        using var archive = new MemoryStream();

        var refused = async () => await rig.Admin.ExportAsync(Callers.Of("acme", Permissions.TenantsManage), acme, archive, Ct);

        await refused.Should().ThrowAsync<PermissionDeniedException>();
        archive.Length.Should().Be(0);
        (await rig.AuditOfAsync(acme)).Should().Contain(r => r.Action == AuditActions.AuthorizationRefused && r.Details["permission"] == Permissions.TenantsExport);
        (await rig.Admin.ExportAsync(Callers.Of("acme", Permissions.TenantsExport), acme, archive, Ct)).Value.Should().NotBeNullOrEmpty();
    }

    private static string Read(ZipArchive zip, string name)
    {
        using var stream = zip.GetEntry(name)!.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

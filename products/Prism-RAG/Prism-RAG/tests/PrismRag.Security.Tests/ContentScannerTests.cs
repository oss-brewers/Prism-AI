using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Storage;
using PrismRag.Knowledge.Contracts;
using PrismRag.Plugins.Scanning.Clamd;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Security.Tests;

/// <summary>
/// The upload scanning hook (FR-FILE-008, WP-9.10) with the clamd-protocol adapter against the test kit's fake daemon: a
/// flagged upload is quarantined, reported and never parsed; a clean one proceeds; a scanner that cannot answer follows
/// the configured failure mode, closed by default and open when the deployment says so.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class ContentScannerTests(PostgresFixture server) : IAsyncLifetime
{
    private FakeScanningDaemon _daemon = null!;
    private SecurityHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _daemon = new FakeScanningDaemon();
        _host = await StartAsync(server, _daemon.Port, failureMode: null);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _daemon.DisposeAsync();
    }

    [Fact]
    public async Task A_flagged_upload__is_quarantined__reported__and_never_parsed()
    {
        var owner = await _host.SignUpAsync("flagged");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace);
        var content = Encoding.UTF8.GetBytes($"An invoice.\n{FakeScanningDaemon.Marker}\n");

        using var refused = await UploadAsync(owner, workspace, $"/api/v1/datasets/{dataset}/documents", "invoice.txt", content);

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await SecurityHost.CodeOfAsync(refused)).Should().Be(UploadErrorCodes.Quarantined);
        var quarantined = await QuarantineAsync(owner, workspace);
        var record = quarantined.Should().ContainSingle().Subject;
        record.Should().BeEquivalentTo(new { FileName = "invoice.txt", Threat = FakeScanningDaemon.Signature, Scanner = ClamdScanner.Name, Source = "upload", SizeBytes = (long)content.Length, UploadedBy = (UserId?)owner.User });
        record.Sha256.Should().Be(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content)));
        (await SecurityHost.ReadAsync<JsonElement>(await owner.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}/documents", workspace: workspace))).GetProperty("items").GetArrayLength().Should().Be(0, "nothing flagged becomes a document");
        (await _host.ScalarAsync<long>("SELECT count(*) FROM ingestion_runs WHERE workspace_id = @workspace", ("workspace", workspace.Value))).Should().Be(0, "nothing flagged is parsed");
        (await _host.ScalarAsync<long>("SELECT count(*) FROM blobs WHERE workspace_id = @workspace", ("workspace", workspace.Value))).Should().Be(0, "nothing flagged is kept as content");
        (await _host.ScalarAsync<long>("SELECT count(*) FROM audit_events WHERE action = 'upload.quarantined' AND workspace_id = @workspace AND target_id = @target", ("workspace", workspace.Value), ("target", record.Id.ToString()))).Should().Be(1);
        (await _host.App.Services.GetRequiredService<IBlobStore>().HeadAsync(BlobKey.Quarantine(workspace, record.Id.ToString("N")), TestContext.Current.CancellationToken)).Should().NotBeNull("the content is kept apart, in the quarantine");
    }

    [Fact]
    public async Task A_clean_upload__is_scanned_and_proceeds()
    {
        var owner = await _host.SignUpAsync("clean");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace);
        var before = _daemon.Scans;

        using var accepted = await UploadAsync(owner, workspace, $"/api/v1/datasets/{dataset}/documents", "notes.txt", Encoding.UTF8.GetBytes("Nothing to see here."));

        accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        _daemon.Scans.Should().Be(before + 1);
        (await QuarantineAsync(owner, workspace)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_file_manager__is_scanned_too()
    {
        var owner = await _host.SignUpAsync("files");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);

        using var refused = await UploadAsync(owner, workspace, "/api/v1/files", "flagged.md", Encoding.UTF8.GetBytes($"# {FakeScanningDaemon.Marker}"));

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await QuarantineAsync(owner, workspace)).Should().ContainSingle().Which.Source.Should().Be("file");
    }

    [Fact]
    public async Task A_scanner_that_does_not_answer__refuses_the_upload_when_the_deployment_fails_closed()
    {
        var owner = await _host.SignUpAsync("closed");
        var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
        var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace);
        _daemon.Mode = FakeScanningDaemonMode.Silent;
        try
        {
            using var refused = await UploadAsync(owner, workspace, $"/api/v1/datasets/{dataset}/documents", "unscanned.txt", Encoding.UTF8.GetBytes("Unscanned."));

            refused.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await SecurityHost.CodeOfAsync(refused)).Should().Be(UploadErrorCodes.ScanUnavailable);
            (await _host.ScalarAsync<long>("SELECT count(*) FROM documents WHERE workspace_id = @workspace", ("workspace", workspace.Value))).Should().Be(0);
        }
        finally
        {
            _daemon.Mode = FakeScanningDaemonMode.Normal;
        }
    }

    [Fact]
    public async Task A_scanner_that_cannot_be_reached__lets_the_upload_through_unscanned_when_the_deployment_fails_open()
    {
        // A port nothing listens on: a daemon of its own, stopped.
        var stopped = new FakeScanningDaemon();
        var port = stopped.Port;
        await stopped.DisposeAsync();
        var host = await StartAsync(server, port, failureMode: "Open");
        await using (host)
        {
            var owner = await host.SignUpAsync("open");
            var workspace = await SecurityHost.PersonalWorkspaceAsync(owner);
            var (dataset, _) = await KnowledgeSeeds.DatasetAsync(owner, workspace);

            using var accepted = await UploadAsync(owner, workspace, $"/api/v1/datasets/{dataset}/documents", "unscanned.txt", Encoding.UTF8.GetBytes("Unscanned, and kept."));

            accepted.StatusCode.Should().Be(HttpStatusCode.Created, await accepted.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            (await host.ScalarAsync<long>("SELECT count(*) FROM audit_events WHERE action = 'upload.scan_skipped' AND workspace_id = @workspace", ("workspace", workspace.Value))).Should().Be(1, "what was kept unscanned is audited");
        }
    }

    private static Task<SecurityHost> StartAsync(PostgresFixture server, int port, string? failureMode)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:1"] = ClamdPlugin.PluginId,
            [$"Prism:Rag:Plugins:Catalogue:{ClamdPlugin.PluginId}:Host"] = "127.0.0.1",
            [$"Prism:Rag:Plugins:Catalogue:{ClamdPlugin.PluginId}:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [$"Prism:Rag:Plugins:Catalogue:{ClamdPlugin.PluginId}:ConnectTimeout"] = "00:00:02",
            ["Prism:Rag:Security:ContentScanning:Timeout"] = "00:00:03",
        };
        if (failureMode is not null)
        {
            settings["Prism:Rag:Security:ContentScanning:FailureMode"] = failureMode;
        }

        return SecurityHost.StartAsync(server, new SecurityHostOptions { Settings = settings, Plugins = [typeof(ClamdPlugin).Assembly] });
    }

    private static async Task<HttpResponseMessage> UploadAsync(Caller owner, WorkspaceId workspace, string path, string fileName, byte[] content)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(content), "files", fileName);
        return await owner.SendAsync(HttpMethod.Post, path, form, workspace);
    }

    private static async Task<List<QuarantinedUploadDto>> QuarantineAsync(Caller owner, WorkspaceId workspace) =>
        await SecurityHost.ReadAsync<List<QuarantinedUploadDto>>(await owner.SendAsync(HttpMethod.Get, "/api/v1/uploads/quarantine", workspace: workspace));
}

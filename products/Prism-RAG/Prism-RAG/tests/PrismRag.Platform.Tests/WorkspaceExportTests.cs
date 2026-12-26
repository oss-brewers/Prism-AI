using PrismRag.Abstractions.Operations;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The export of a workspace (NFR-PRIV-004) through the whole API host and its ingestion workers: the archive holds its
/// datasets and their settings, the original documents, the chunks, the assistants, the conversations, and the agent and
/// pipeline definitions in the documented layout, and no secret; only owners and admins export; the download expires.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class WorkspaceExportTests(PostgresFixture server) : IAsyncLifetime
{
    private const string CredentialValue = "the-credential-that-stays-home";
    private static readonly TimeSpan _lifetime = TimeSpan.FromSeconds(10);
    private readonly ScriptedCompletions _script = new();
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(
        server,
        workers: true,
        new Dictionary<string, string?> { ["Prism:Rag:Platform:Export:DownloadLifetime"] = _lifetime.ToString() },
        _script);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task The_archive__holds_every_listed_resource_in_the_documented_layout__and_contains_no_secret()
    {
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Exported");
        await DataLifecycleApi.ModelsAsync(owner, team);
        (await owner.Browser.PostAsync("/api/v1/tool-credentials", new { name = "search-service", kind = "api-key", value = CredentialValue })).StatusCode.Should().Be(HttpStatusCode.Created);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Handbook");
        const string Content = "The handbook explains the night shift at the lighthouse and the keeper's log.";
        var document = await DataLifecycleApi.DocumentAsync(owner, team, dataset, "handbook.txt", Content, parse: true);
        await DataLifecycleApi.IndexedAsync(owner, team, dataset, document);
        var assistant = await DataLifecycleApi.AssistantAsync(owner, team, "Keeper");
        _script.Answer("The keeper writes the log at midnight.");
        var answered = await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/completions", new { question = "When is the log written?", stream = false }));
        var conversation = answered.GetProperty("conversation").GetProperty("id").GetString()!;
        var agent = (await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/agents", new { name = "Exported agent" }))).GetProperty("id").GetString()!;
        var pipeline = (await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/pipelines", new { name = "Exported pipeline" }))).GetProperty("id").GetString()!;

        var export = await ExportAsync(owner, team);
        using var archive = await DownloadAsync(owner, team, export);
        var entries = archive.Entries.ToDictionary(entry => entry.FullName, Read, StringComparer.Ordinal);

        export.Status.Should().Be("succeeded");
        export.DownloadPath.Should().Be($"/api/v1/workspaces/{team}/exports/{export.OperationId}/download");
        entries.Keys.Should().Contain(
        [
            "manifest.json",
            "datasets/datasets.json",
            $"datasets/{dataset}/documents.json",
            $"datasets/{dataset}/documents/{document}/handbook.txt",
            $"datasets/{dataset}/chunks/{document}.jsonl",
            "assistants/assistants.json",
            $"conversations/{conversation}.json",
            $"agents/{agent}.json",
            $"pipelines/{pipeline}.json",
        ]);
        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        manifest.RootElement.GetProperty("format").GetString().Should().Be("prismrag.workspace-export");
        manifest.RootElement.GetProperty("version").GetInt32().Should().Be(1);
        manifest.RootElement.GetProperty("workspace").GetString().Should().Be(team.ToString());
        manifest.RootElement.GetProperty("sections").EnumerateObject().Select(section => section.Name).Should().BeEquivalentTo(["agents", "assistants", "datasets", "pipelines"]);
        entries[$"datasets/{dataset}/documents/{document}/handbook.txt"].Should().Be(Content);
        entries[$"datasets/{dataset}/chunks/{document}.jsonl"].Should().Contain("lighthouse");
        entries["datasets/datasets.json"].Should().Contain("Handbook");
        entries[$"conversations/{conversation}.json"].Should().Contain("The keeper writes the log at midnight.").And.Contain("When is the log written?");
        entries[$"agents/{agent}.json"].Should().Contain("Exported agent");
        entries[$"pipelines/{pipeline}.json"].Should().Contain("Exported pipeline");
        entries.Where(entry => entry.Value.Contains(ScriptedModelProvider.ValidKey, StringComparison.Ordinal) || entry.Value.Contains(CredentialValue, StringComparison.Ordinal))
            .Select(entry => entry.Key).Should().BeEmpty("an export names credentials and keys, never their values");
        (await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'workspace.exported' AND target_id = @p0", team.ToString())).Should().Be(1);
    }

    [Fact]
    public async Task Only_owners_and_admins_may_export__and_the_download_link_expires()
    {
        var owner = await _api.SignUpAsync("Owner");
        var admin = await _api.SignUpAsync("Admin");
        var editor = await _api.SignUpAsync("Editor");
        var team = await DataLifecycleApi.TeamAsync(owner, "Guarded", (admin, "admin"), (editor, "editor"));
        editor.Browser.Workspace = team;
        admin.Browser.Workspace = team;

        var refused = await editor.Browser.PostAsync($"/api/v1/workspaces/{team}/exports", null);
        var export = await ExportAsync(admin, team);
        var listedByEditor = await editor.Browser.GetAsync($"/api/v1/workspaces/{team}/exports");
        var downloadByEditor = await editor.Browser.GetAsync(export.DownloadPath!);
        using (var archive = await DownloadAsync(admin, team, export))
        {
            archive.GetEntry("manifest.json").Should().NotBeNull();
        }

        await Task.Delay(_lifetime + TimeSpan.FromSeconds(1), Cancellation);
        var expired = await DataLifecycleApi.ProblemAsync(await admin.Browser.GetAsync(export.DownloadPath!));
        var status = await DataLifecycleApi.ReadAsync<WorkspaceExportResponse>(await admin.Browser.GetAsync($"/api/v1/workspaces/{team}/exports/{export.OperationId}"));

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        listedByEditor.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        downloadByEditor.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (expired.Status, expired.Code).Should().Be((HttpStatusCode.NotFound, DataLifecycleErrorCodes.ExportExpired));
        status.Status.Should().Be("expired");
        status.DownloadPath.Should().BeNull();
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static async Task<WorkspaceExportResponse> ExportAsync(ApiUser user, WorkspaceId workspace)
    {
        user.Browser.Workspace = workspace;
        var started = await user.Browser.PostAsync($"/api/v1/workspaces/{workspace}/exports", null);
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(Cancellation));
        var export = await DataLifecycleApi.ReadAsync<WorkspaceExportResponse>(started);
        await Eventually.BecomesTrueAsync(
            async () => (export = await DataLifecycleApi.ReadAsync<WorkspaceExportResponse>(await user.Browser.GetAsync($"/api/v1/workspaces/{workspace}/exports/{export.OperationId}"))).Status is "succeeded" or "failed",
            "the export job writes the archive",
            TimeSpan.FromMinutes(2),
            Cancellation);
        export.Status.Should().Be("succeeded");
        return export;
    }

    private static async Task<ZipArchive> DownloadAsync(ApiUser user, WorkspaceId workspace, WorkspaceExportResponse export)
    {
        user.Browser.Workspace = workspace;
        var response = await user.Browser.GetAsync(export.DownloadPath!);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        return new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync(Cancellation)), ZipArchiveMode.Read);
    }
}

using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The export of a tenant (NFR-PRIV-004; L09, section 9; C6.5) through the whole API host and its ingestion workers: the
/// archive holds a section of every module that keeps the tenant's data, in the documented layout, and no secret; only an
/// operator exports; the download expires.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class ExportTests(PostgresFixture server) : IAsyncLifetime
{
    private static readonly TimeSpan _lifetime = TimeSpan.FromSeconds(10);
    // Retrieval is the product's own, over the ingested documents: the round trip compares what it finds.
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(
        server,
        workers: true,
        new Dictionary<string, string?> { ["Prism:Rag:Platform:Export:DownloadLifetime"] = _lifetime.ToString() },
        _script);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task The_archive__holds_a_section_of_every_module_in_the_documented_layout__and_contains_no_secret()
    {
        var administrator = await _api.AdministratorAsync();
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Exported");
        await DataLifecycleApi.ModelsAsync(owner, team);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Handbook");
        const string Content = "The handbook explains the night shift at the lighthouse and the keeper's log.";
        var document = await DataLifecycleApi.DocumentAsync(owner, team, dataset, "handbook.txt", Content, parse: true);
        await DataLifecycleApi.IndexedAsync(owner, team, dataset, document);
        owner.Browser.Workspace = team;
        var memory = (await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.PostAsync("/api/v1/memories", new { name = "Keeper", embeddingModel = DataLifecycleApi.EmbeddingModel, sharingScope = "workspace" }))).GetProperty("id").GetString()!;
        (await owner.Browser.PostAsync($"/api/v1/memories/{memory}/messages", new { messages = new[] { new { role = "user", content = "The keeper prefers the north lamp." } } })).StatusCode.Should().Be(HttpStatusCode.Accepted);
        var skill = await PutSkillAsync(owner, "keeper-log");

        var export = await ExportAsync(administrator, team);
        using var archive = await DownloadAsync(administrator, team, export);
        var entries = archive.Entries.ToDictionary(entry => entry.FullName, Read, StringComparer.Ordinal);

        export.Status.Should().Be("succeeded");
        export.DownloadPath.Should().Be($"/rag/v1/admin/tenants/{team}/exports/{export.OperationId}/download");
        entries.Keys.Should().Contain(
        [
            "manifest.json",
            "datasets/datasets.json",
            $"datasets/{dataset}/documents.json",
            $"datasets/{dataset}/documents/{document}/handbook.txt",
            $"datasets/{dataset}/chunks/{document}.jsonl",
            "memories/memories.json",
            $"memories/{Guid.Parse(memory):N}/messages.jsonl",
            $"memories/{Guid.Parse(memory):N}/items.jsonl",
            $"templates/skills/keeper-log@{skill}/SKILL.md",
            "connectors/sources.json",
            "connectors/links.json",
            "compilation/artifacts.jsonl",
            "compilation/edges.jsonl",
        ]);
        using var manifest = JsonDocument.Parse(entries["manifest.json"]);
        manifest.RootElement.GetProperty("format").GetString().Should().Be("prismrag.tenant-export");
        manifest.RootElement.GetProperty("version").GetInt32().Should().Be(1);
        manifest.RootElement.GetProperty("tenant").GetString().Should().Be(team.ToString());
        manifest.RootElement.GetProperty("sections").EnumerateObject().Select(section => section.Name).Should().Contain(["datasets", "memories", "templates", "connectors", "compilation"]);
        entries[$"datasets/{dataset}/documents/{document}/handbook.txt"].Should().Be(Content);
        entries[$"datasets/{dataset}/chunks/{document}.jsonl"].Should().Contain("lighthouse");
        entries["datasets/datasets.json"].Should().Contain("Handbook");
        entries["memories/memories.json"].Should().Contain("Keeper");
        entries[$"memories/{Guid.Parse(memory):N}/messages.jsonl"].Should().Contain("north lamp");
        entries[$"templates/skills/keeper-log@{skill}/SKILL.md"].Should().Contain("keeper's log");
        entries.Where(entry => entry.Value.Contains(ScriptedModelProvider.ValidKey, StringComparison.Ordinal))
            .Select(entry => entry.Key).Should().BeEmpty("an export names credentials and keys, never their values");
        await _api.Audit.WaitForAsync(record => record.Action == "tenant.exported" && record.TargetId == team.ToString(), cancellationToken: Cancellation);
    }

    [Fact]
    public async Task A_tenant_exported_and_imported_into_an_empty_deployment__retrieves_the_same_passages_for_the_fixture_questions()
    {
        string[] questions = ["Who keeps the lighthouse log at night?", "What does the harbour master inspect each morning?", "Where are the spare lamps stored?"];
        string[] documents =
        [
            "The lighthouse keeper writes the night log by hand. Each entry records the weather, the passing ships and the state of the lamp.",
            "Every morning the harbour master inspects the moorings and the tide gauge, and notes any damage to the quay.",
            "The spare lamps are stored in the oil room beneath the lantern gallery, beside the brass polish and the wicks.",
        ];
        var administrator = await _api.AdministratorAsync();
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Harbour");
        await DataLifecycleApi.ModelsAsync(owner, team);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Harbour handbook");
        foreach (var (text, index) in documents.Select((text, index) => (text, index)))
        {
            var id = await DataLifecycleApi.DocumentAsync(owner, team, dataset, $"page-{index}.txt", text, parse: true);
            await DataLifecycleApi.IndexedAsync(owner, team, dataset, id);
        }

        var original = await PassagesAsync(owner, team, dataset, questions);
        var export = await ExportAsync(administrator, team);
        using var archive = await DownloadAsync(administrator, team, export);

        await using var empty = await DataLifecycleApi.StartAsync(server, workers: true, script: new ScriptedCompletions { ScriptRetrieval = false });
        var importer = await empty.SignUpAsync("Importer");
        var imported = await DataLifecycleApi.TeamAsync(importer, "Harbour again");
        var datasets = await ImportAsync(importer, imported, archive);
        var restored = await PassagesAsync(importer, imported, datasets[dataset], questions);

        original.Values.Should().AllSatisfy(passages => passages.Should().NotBeEmpty());
        restored.Should().BeEquivalentTo(original, "the imported tenant retrieves the same passages for each question");
    }

    [Fact]
    public async Task Only_an_operator_may_export__and_the_download_link_expires()
    {
        var administrator = await _api.AdministratorAsync();
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Guarded");
        owner.Browser.Workspace = team;

        var refused = await owner.Browser.PostAsync($"/api/v1/admin/tenants/{team}:export", null);
        var export = await ExportAsync(administrator, team);
        var listedByOwner = await owner.Browser.GetAsync($"/api/v1/admin/tenants/{team}/exports");
        var downloadByOwner = await owner.Browser.GetAsync(export.DownloadPath!);
        using (var archive = await DownloadAsync(administrator, team, export))
        {
            archive.GetEntry("manifest.json").Should().NotBeNull();
        }

        await Task.Delay(_lifetime + TimeSpan.FromSeconds(1), Cancellation);
        var expired = await DataLifecycleApi.ProblemAsync(await administrator.Browser.GetAsync(export.DownloadPath!));
        var status = await DataLifecycleApi.ReadAsync<TenantExportResponse>(await administrator.Browser.GetAsync($"/api/v1/admin/tenants/{team}/exports/{export.OperationId}"));

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        listedByOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        downloadByOwner.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (expired.Status, expired.Code).Should().Be((HttpStatusCode.NotFound, DataLifecycleErrorCodes.ExportExpired));
        status.Status.Should().Be("expired");
        status.DownloadPath.Should().BeNull();
    }

    // The smallest import a host needs to move a tenant's knowledge: each dataset of the archive made again with its
    // embedding model, and each original document uploaded to it and ingested. The new datasets, by the archived ids.
    private static async Task<IReadOnlyDictionary<string, string>> ImportAsync(ApiUser importer, TenantId tenant, ZipArchive archive)
    {
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        using var datasets = JsonDocument.Parse(Read(archive.GetEntry("datasets/datasets.json")!));
        foreach (var dataset in datasets.RootElement.EnumerateArray())
        {
            var id = dataset.GetProperty("id").GetString()!;
            var (created, _) = await DataLifecycleApi.DatasetAsync(importer, tenant, dataset.GetProperty("name").GetString());
            made[id] = created;
            using var documents = JsonDocument.Parse(Read(archive.GetEntry($"datasets/{id}/documents.json")!));
            foreach (var document in documents.RootElement.EnumerateArray().OrderBy(document => document.GetProperty("name").GetString(), StringComparer.Ordinal))
            {
                var name = document.GetProperty("name").GetString()!;
                var content = Read(archive.GetEntry($"datasets/{id}/documents/{document.GetProperty("id").GetString()}/{name}")!);
                var uploaded = await DataLifecycleApi.DocumentAsync(importer, tenant, created, name, content, parse: true);
                await DataLifecycleApi.IndexedAsync(importer, tenant, created, uploaded);
            }
        }

        return made;
    }

    // The texts of the passages retrieved for each question, in their order.
    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> PassagesAsync(ApiUser user, TenantId tenant, string dataset, IReadOnlyList<string> questions)
    {
        user.Browser.Workspace = tenant;
        var passages = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var question in questions)
        {
            var response = await DataLifecycleApi.ReadAsync<JsonElement>(await user.Browser.PostAsync("/api/v1/retrieval", new { question, datasets = new[] { dataset }, settings = new { topN = 3, similarityThreshold = 0.0 } }));
            passages[question] = [.. response.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString()!)];
        }

        return passages;
    }

    private static async Task<string> PutSkillAsync(ApiUser owner, string name)
    {
        using var form = new MultipartFormDataContent();
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: Writes the keeper's log.\n---\nWrite the keeper's log each night.\n"));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/markdown");
        form.Add(content, "files", "SKILL.md");
        var put = await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.SendContentAsync(HttpMethod.Put, $"/api/v1/skills/{name}/versions", form));
        return put.GetProperty("version").GetString()!["sha256:".Length..];
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static async Task<TenantExportResponse> ExportAsync(ApiUser user, TenantId workspace)
    {
        var started = await user.Browser.PostAsync($"/api/v1/admin/tenants/{workspace}:export", null);
        started.StatusCode.Should().Be(HttpStatusCode.Accepted, await started.Content.ReadAsStringAsync(Cancellation));
        var export = await DataLifecycleApi.ReadAsync<TenantExportResponse>(started);
        await Eventually.BecomesTrueAsync(
            async () => (export = await DataLifecycleApi.ReadAsync<TenantExportResponse>(await user.Browser.GetAsync($"/api/v1/admin/tenants/{workspace}/exports/{export.OperationId}"))).Status is "succeeded" or "failed",
            "the export job writes the archive",
            TimeSpan.FromMinutes(2),
            Cancellation);
        export.Status.Should().Be("succeeded");
        return export;
    }

    private static async Task<ZipArchive> DownloadAsync(ApiUser user, TenantId workspace, TenantExportResponse export)
    {
        user.Browser.Workspace = workspace;
        var response = await user.Browser.GetAsync(export.DownloadPath!);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Cancellation));
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/zip");
        return new ZipArchive(new MemoryStream(await response.Content.ReadAsByteArrayAsync(Cancellation)), ZipArchiveMode.Read);
    }
}

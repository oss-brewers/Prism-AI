using PrismRag.Abstractions.Operations;
using System.Net;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The right to erasure (NFR-PRIV-003) through the whole API host and its ingestion workers: after a document, a dataset
/// and a workspace are deleted, the deletion check of the administration finds no row of the database, no index record
/// (chunk and vector), no blob and no message content of them, and the embedding cache keeps no vector of their text;
/// what other documents, datasets and workspaces keep is left alone.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class DeletionCompletenessTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly ScriptedCompletions _script = new();
    private DataLifecycleApi _api = null!;
    private ApiUser _administrator = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _api = await DataLifecycleApi.StartAsync(server, workers: true, script: _script);
        _administrator = await _api.AdministratorAsync();
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task After_document_and_dataset_deletion__no_chunk_vector_cache_entry_or_blob_remains()
    {
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Doomed data");
        await DataLifecycleApi.ModelsAsync(owner, team);
        var (kept, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Kept");
        var (doomed, _) = await DataLifecycleApi.DatasetAsync(owner, team, "Doomed");
        var keptDocument = await IndexedAsync(owner, team, kept, "kept.txt", "The kept dataset holds the recipe for lemon cake, which stays.");
        var cacheOfKept = await CacheAsync(team);
        var sibling = await IndexedAsync(owner, team, doomed, "sibling.txt", "The sibling document describes the harbour lighthouse in winter.");
        var cacheBeforeDeleted = await CacheAsync(team);
        var deleted = await IndexedAsync(owner, team, doomed, "deleted.txt", "The deleted document describes the mountain observatory at night.");
        var before = await CheckAsync("document", deleted, team, doomed);

        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/datasets/{doomed}/documents/{deleted}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await Eventually.BecomesTrueAsync(async () => await CacheAsync(team) == cacheBeforeDeleted, "the deleted document's vectors leave the embedding cache", TimeSpan.FromSeconds(30), Cancellation);
        var document = await CompleteAsync("document", deleted, team, doomed);
        var siblingStays = await CheckAsync("document", sibling, team, doomed);
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/datasets/{doomed}", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await Eventually.BecomesTrueAsync(async () => await _api.ScalarAsync("SELECT count(*) FROM datasets WHERE id = @p0", DatasetId.Parse(doomed).Value) == 0, "the purge job removes the dataset", TimeSpan.FromMinutes(1), Cancellation);
        await Eventually.BecomesTrueAsync(async () => await CacheAsync(team) == cacheOfKept, "the dataset's vectors leave the embedding cache", TimeSpan.FromSeconds(30), Cancellation);
        var dataset = await CompleteAsync("dataset", doomed, team);
        var siblingGone = await CompleteAsync("document", sibling, team, doomed);
        var keptStays = await CheckAsync("document", keptDocument, team, kept);

        before.Complete.Should().BeFalse("the check finds a document that is still there");
        before.Remnants.Should().Contain(remnant => remnant.Store == "index").And.Contain(remnant => remnant.Store == "database");
        document.Remnants.Should().BeEmpty(Describe(document));
        document.Complete.Should().BeTrue();
        document.Checked.Should().Contain(["database", "blobs", "knowledge"]);
        siblingStays.Complete.Should().BeFalse("deleting one document leaves the others of its dataset");
        dataset.Remnants.Should().BeEmpty(Describe(dataset));
        siblingGone.Remnants.Should().BeEmpty(Describe(siblingGone));
        keptStays.Complete.Should().BeFalse("another dataset keeps its documents");
    }

    [Fact(Skip = "Workspace deletion left with the Identity module (C3.4); the test returns on tenant erasure under admin/tenants in C3.5.")]
    public async Task After_workspace_deletion__no_row_index_record_message_or_blob_remains__and_another_workspace_keeps_its_own()
    {
        var owner = await _api.SignUpAsync("Owner");
        var team = await DataLifecycleApi.TeamAsync(owner, "Doomed workspace");
        await DataLifecycleApi.ModelsAsync(owner, team);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, team);
        await IndexedAsync(owner, team, dataset, "notes.txt", "The workspace notes speak of the copper mine and its tunnels.");
        var assistant = await DataLifecycleApi.AssistantAsync(owner, team, "Helper");
        _script.Answer("The copper mine has three tunnels.");
        (await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/completions", new { question = "How many tunnels?", stream = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await _api.ScalarAsync("SELECT count(*) FROM messages WHERE workspace_id = @p0", team.Value)).Should().BeGreaterThan(0);
        await DataLifecycleApi.ModelsAsync(owner, owner.Personal);
        var (elsewhere, _) = await DataLifecycleApi.DatasetAsync(owner, owner.Personal);
        var keptDocument = await IndexedAsync(owner, owner.Personal, elsewhere, "own.txt", "The personal workspace keeps its own notes on gardening.");
        var before = await CheckAsync("workspace", team.ToString(), team);

        owner.Browser.Workspace = null;
        (await owner.Browser.SendAsync(HttpMethod.Delete, $"/api/v1/workspaces/{team}", null)).StatusCode.Should().Be(HttpStatusCode.Accepted);
        await Eventually.BecomesTrueAsync(
            async () => await _api.ScalarAsync("SELECT count(*) FROM audit_events WHERE action = 'workspace.deletion_completed' AND target_id = @p0", team.ToString()) > 0,
            "the deletion job records its completion",
            TimeSpan.FromMinutes(2),
            Cancellation);
        var after = await CompleteAsync("workspace", team.ToString(), team);
        var other = await CheckAsync("document", keptDocument, owner.Personal, elsewhere);

        before.Complete.Should().BeFalse();
        before.Remnants.Should().Contain(remnant => remnant.Location == "messages");
        after.Remnants.Should().BeEmpty(Describe(after));
        after.Complete.Should().BeTrue();
        (await _api.ScalarAsync("SELECT count(*) FROM messages WHERE workspace_id = @p0", team.Value)).Should().Be(0);
        (await _api.ScalarAsync("SELECT count(*) FROM embedding_cache WHERE workspace_id = @p0", team.Value)).Should().Be(0);
        other.Complete.Should().BeFalse("the other workspace keeps its document");
    }

    [Fact]
    public async Task The_check__is_for_platform_administrators__and_refuses_a_target_it_cannot_read()
    {
        var owner = await _api.SignUpAsync("Owner");

        var refused = await owner.Browser.GetAsync($"/api/v1/admin/deletion-check?kind=workspace&id={owner.Personal}&workspace={owner.Personal}");
        var invalid = await DataLifecycleApi.ProblemAsync(await _administrator.Browser.GetAsync($"/api/v1/admin/deletion-check?kind=chunk&id=x&workspace={owner.Personal}"));

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (invalid.Status, invalid.Code).Should().Be((HttpStatusCode.BadRequest, DataLifecycleErrorCodes.InvalidTarget));
    }

    private async Task<DeletionReportResponse> CheckAsync(string kind, string id, WorkspaceId workspace, string? dataset = null) =>
        await DataLifecycleApi.ReadAsync<DeletionReportResponse>(await _administrator.Browser.GetAsync(
            $"/api/v1/admin/deletion-check?kind={kind}&id={id}&workspace={workspace}{(dataset is null ? string.Empty : "&dataset=" + dataset)}"));

    // What a deletion derived goes in the background, through the deletion's events: the check is asked until it holds.
    private async Task<DeletionReportResponse> CompleteAsync(string kind, string id, WorkspaceId workspace, string? dataset = null)
    {
        var report = await CheckAsync(kind, id, workspace, dataset);
        for (var attempt = 0; attempt < 60 && !report.Complete; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), Cancellation);
            report = await CheckAsync(kind, id, workspace, dataset);
        }

        return report;
    }

    private static string Describe(DeletionReportResponse report) => string.Join("; ", report.Remnants.Select(remnant => $"{remnant.Store} {remnant.Location}: {remnant.Count}"));

    private Task<long> CacheAsync(WorkspaceId workspace) => _api.ScalarAsync("SELECT count(*) FROM embedding_cache WHERE workspace_id = @p0", workspace.Value);

    private static async Task<string> IndexedAsync(ApiUser owner, WorkspaceId workspace, string dataset, string name, string content)
    {
        var document = await DataLifecycleApi.DocumentAsync(owner, workspace, dataset, name, content, parse: true);
        await DataLifecycleApi.IndexedAsync(owner, workspace, dataset, document);
        return document;
    }
}

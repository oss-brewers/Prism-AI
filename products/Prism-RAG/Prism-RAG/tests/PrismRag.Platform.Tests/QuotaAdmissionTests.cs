using PrismRag.Abstractions.Operations;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Platform.Application;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// Each admission point of new work enforces its quotas through the whole API host (FR-ADM-007; design document 07,
/// section 6): an upload its storage and documents, the start of an ingestion run its pages, the start of a run its
/// concurrent runs and tokens, and the start of a completion its tokens; a refusal is 429 <c>quota.exceeded</c>.
/// </summary>
[Trait("Category", "Component")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class QuotaAdmissionTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly ScriptedCompletions _script = new();
    private DataLifecycleApi _api = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private QuotaService Quotas => _api.Services.GetRequiredService<QuotaService>();

    public async ValueTask InitializeAsync() => _api = await DataLifecycleApi.StartAsync(server, workers: false, script: _script);

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task Upload__is_refused_at_the_documents_limit__and_past_the_storage_limit()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        await DataLifecycleApi.ModelsAsync(owner, workspace);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, workspace);
        await Quotas.SetAsync(workspace, QuotaKind.Documents, new SetQuotaRequest(null, 1), Cancellation);

        var first = await DataLifecycleApi.UploadAsync(owner, workspace, dataset, "first.txt", "The first document.");
        var second = await ProblemAsync(await DataLifecycleApi.UploadAsync(owner, workspace, dataset, "second.txt", "The second document."));
        await Quotas.SetAsync(workspace, QuotaKind.Documents, new SetQuotaRequest(null, null), Cancellation);
        await Quotas.SetAsync(workspace, QuotaKind.Storage, new SetQuotaRequest(null, 64), Cancellation);
        var large = await ProblemAsync(await DataLifecycleApi.UploadAsync(owner, workspace, dataset, "large.txt", new string('x', 400)));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        large.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded), "the request declares more bytes than the storage left");
        (await _api.ScalarAsync("SELECT count(*) FROM documents WHERE workspace_id = @p0", workspace.Value)).Should().Be(1, "a refused upload keeps nothing");
    }

    [Fact]
    public async Task Ingestion_start__is_refused_once_the_tenants_chunks_reach_their_limit()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        await DataLifecycleApi.ModelsAsync(owner, workspace);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, workspace);
        var document = await DataLifecycleApi.DocumentAsync(owner, workspace, dataset, "chunks.txt", "A document to parse.");
        await Quotas.SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(null, 0), Cancellation);

        var refused = await ProblemAsync(await owner.Browser.PostAsync($"/api/v1/datasets/{dataset}/documents:parse", new { documentIds = new[] { document } }));
        var status = await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents/{document}"));
        await Quotas.SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(null, 100), Cancellation);
        var admitted = await owner.Browser.PostAsync($"/api/v1/datasets/{dataset}/documents:parse", new { documentIds = new[] { document } });

        refused.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        status.GetProperty("status").GetString().Should().Be("pending", "no run was queued");
        admitted.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task A_dataset_and_a_memory__are_refused_before_they_are_made__once_their_limit_is_reached()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        owner.Browser.Workspace = workspace;
        await Quotas.SetAsync(workspace, QuotaKind.Datasets, new SetQuotaRequest(null, 1), Cancellation);
        await Quotas.SetAsync(workspace, QuotaKind.Memories, new SetQuotaRequest(null, 0), Cancellation);

        var first = await owner.Browser.PostAsync("/api/v1/datasets", new { name = "First" });
        var second = await ProblemAsync(await owner.Browser.PostAsync("/api/v1/datasets", new { name = "Second" }));
        var memory = await ProblemAsync(await owner.Browser.PostAsync("/api/v1/memories", new { name = "Notes" }));

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        memory.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        (await _api.ScalarAsync("SELECT count(*) FROM datasets WHERE workspace_id = @p0", workspace.Value)).Should().Be(1, "a refused creation makes nothing");
    }

    private static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response)
    {
        var (status, code, _) = await DataLifecycleApi.ProblemAsync(response);
        return (status, code);
    }
}

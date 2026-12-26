using PrismRag.Abstractions.Operations;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.Platform.Application;
using PrismRag.SharedKernel.Ids;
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
    public async Task Ingestion_start__is_refused_once_the_pages_of_the_month_are_used_up()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        await DataLifecycleApi.ModelsAsync(owner, workspace);
        var (dataset, _) = await DataLifecycleApi.DatasetAsync(owner, workspace);
        var document = await DataLifecycleApi.DocumentAsync(owner, workspace, dataset, "pages.txt", "A document to parse.");
        await Quotas.SetAsync(workspace, QuotaKind.PagesPerMonth, new SetQuotaRequest(null, 10), Cancellation);
        await Quotas.RecordAsync(workspace, QuotaKind.PagesPerMonth, 10, Cancellation);

        var refused = await ProblemAsync(await owner.Browser.PostAsync($"/api/v1/datasets/{dataset}/documents:parse", new { documentIds = new[] { document } }));
        var status = await DataLifecycleApi.ReadAsync<JsonElement>(await owner.Browser.GetAsync($"/api/v1/datasets/{dataset}/documents/{document}"));
        await Quotas.SetAsync(workspace, QuotaKind.PagesPerMonth, new SetQuotaRequest(null, 100), Cancellation);
        var admitted = await owner.Browser.PostAsync($"/api/v1/datasets/{dataset}/documents:parse", new { documentIds = new[] { document } });

        refused.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        status.GetProperty("status").GetString().Should().Be("pending", "no run was queued");
        admitted.StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task Run_start__is_refused_at_the_concurrent_runs_limit_and_once_the_tokens_are_used_up__a_child_run_is_not()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        var admission = _api.Services.GetRequiredService<IRunAdmission>();
        var request = new RunRequest(workspace, new WorkflowRef("agent-1", "version-1", RunKind.Agent), JsonSerializer.SerializeToElement(new { query = "q" }));

        await admission.AdmitAsync(request, Cancellation);
        await Quotas.SetAsync(workspace, QuotaKind.ConcurrentRuns, new SetQuotaRequest(null, 0), Cancellation);
        var concurrency = await Refusal(() => admission.AdmitAsync(request, Cancellation));
        await Quotas.SetAsync(workspace, QuotaKind.ConcurrentRuns, new SetQuotaRequest(null, null), Cancellation);
        await Quotas.SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 5), Cancellation);
        await Quotas.RecordAsync(workspace, QuotaKind.TokensPerMonth, 5, Cancellation);
        var tokens = await Refusal(() => admission.AdmitAsync(request, Cancellation));
        await admission.AdmitAsync(request with { ParentRun = RunId.New() }, Cancellation);

        concurrency.Code.Should().Be(QuotaErrorCodes.Exceeded);
        tokens.Code.Should().Be(QuotaErrorCodes.Exceeded);
        tokens.Message.Should().Contain("tokens this month");
    }

    [Fact]
    public async Task Completion_start__is_refused_once_the_tokens_are_used_up__before_the_model_is_asked()
    {
        var owner = await _api.SignUpAsync("Owner");
        var workspace = owner.Personal;
        await DataLifecycleApi.ModelsAsync(owner, workspace);
        var assistant = await DataLifecycleApi.AssistantAsync(owner, workspace, "Helper");
        await Quotas.SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 5), Cancellation);
        await Quotas.RecordAsync(workspace, QuotaKind.TokensPerMonth, 5, Cancellation);
        var asked = _script.ChatRequests;

        var refused = await ProblemAsync(await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/completions", new { question = "Hello?", stream = false }));
        var askedWhenRefused = _script.ChatRequests;
        await Quotas.SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, null), Cancellation);
        _script.Answer("Hello!");
        var answered = await owner.Browser.PostAsync($"/api/v1/assistants/{assistant}/completions", new { question = "Hello?", stream = false });

        refused.Should().Be((HttpStatusCode.TooManyRequests, QuotaErrorCodes.Exceeded));
        askedWhenRefused.Should().Be(asked);
        answered.StatusCode.Should().Be(HttpStatusCode.OK, await answered.Content.ReadAsStringAsync(Cancellation));
    }

    private static async Task<(HttpStatusCode Status, string? Code)> ProblemAsync(HttpResponseMessage response)
    {
        var (status, code, _) = await DataLifecycleApi.ProblemAsync(response);
        return (status, code);
    }

    private static async Task<RunAdmissionException> Refusal(Func<ValueTask> admit)
    {
        try
        {
            await admit();
        }
        catch (RunAdmissionException refused)
        {
            return refused;
        }

        throw new InvalidOperationException("The run was admitted.");
    }
}

using PrismRag.Abstractions.Operations;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The reactions to uploads and deletions (FR-ING-003) against a scripted ingestion service: which refusals of a start
/// leave the event handled and which fail it so that it is delivered again; and the sample a test run's Begin reads.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IngestionReactionTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    private static readonly DatasetId _dataset = DatasetId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string, bool> Refusals { get; } = new()
    {
        { "conflict", true },
        { "not-found", true },
        { "quota", true },
        { "validation", false },
        { "forbidden", false },
    };

    private static Error RefusalOf(string kind) => kind switch
    {
        "conflict" => Error.Conflict("ingestion.run_active", "The document has a run."),
        "not-found" => Error.NotFound("knowledge.document_not_found", "The document was deleted."),
        "quota" => Error.Forbidden(QuotaErrorCodes.Exceeded, "The workspace parsed its pages for the month."),
        "validation" => Error.Validation("ingestion.invalid", "Too many documents."),
        _ => Error.Forbidden("auth.forbidden", "No."),
    };

    [Fact]
    public async Task An_upload_without_automatic_parsing_or_documents__starts_nothing()
    {
        var ingestion = new ScriptedIngestion();
        var upload = new AutoParseOnUpload(ingestion);

        var manual = await upload.HandleAsync(new DocumentsUploaded(_workspace, _dataset, [DocumentId.New()], AutoParse: false), null!, Cancellation);
        var empty = await upload.HandleAsync(new DocumentsUploaded(_workspace, _dataset, [], AutoParse: true), null!, Cancellation);

        manual.IsSuccess.Should().BeTrue();
        empty.IsSuccess.Should().BeTrue();
        ingestion.Started.Should().BeEmpty();
    }

    [Fact]
    public async Task An_upload_with_automatic_parsing__starts_the_runs_of_its_documents_in_its_workspace()
    {
        var documents = new[] { DocumentId.New(), DocumentId.New() };
        var ingestion = new ScriptedIngestion();
        var upload = new AutoParseOnUpload(ingestion);

        var result = await upload.HandleAsync(new DocumentsUploaded(_workspace, _dataset, documents, AutoParse: true), null!, Cancellation);

        result.IsSuccess.Should().BeTrue();
        var (dataset, request, trigger, workspace) = ingestion.Started.Should().ContainSingle().Which;
        dataset.Should().Be(_dataset);
        request.DocumentIds.Should().Equal(documents);
        trigger.Should().Be(IngestionTriggers.Upload);
        workspace.Should().Be(_workspace, "the runs are started in the workspace of the upload");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task A_refused_start__leaves_the_event_handled_only_for_a_busy_deleted_or_over_quota_document(string refusal, bool handled)
    {
        var ingestion = new ScriptedIngestion { StartAnswer = RefusalOf(refusal) };
        var upload = new AutoParseOnUpload(ingestion);

        var result = await upload.HandleAsync(new DocumentsUploaded(_workspace, _dataset, [DocumentId.New()], AutoParse: true), null!, Cancellation);

        result.IsSuccess.Should().Be(handled);
        if (!handled)
        {
            result.Error.Code.Should().Be(RefusalOf(refusal).Code);
        }
    }

    [Fact]
    public async Task A_deletion__cancels_the_runs_of_its_documents__and_a_refusal_fails_the_event()
    {
        var documents = new[] { DocumentId.New() };
        var ingestion = new ScriptedIngestion();
        var delete = new CancelOnDelete(ingestion);

        var none = await delete.HandleAsync(new DocumentsDeleted(_workspace, _dataset, []), null!, Cancellation);
        var cancelled = await delete.HandleAsync(new DocumentsDeleted(_workspace, _dataset, documents), null!, Cancellation);
        ingestion.CancelAnswer = Error.NotFound("knowledge.dataset_not_found", "The dataset was deleted.");
        var refused = await delete.HandleAsync(new DocumentsDeleted(_workspace, _dataset, documents), null!, Cancellation);

        none.IsSuccess.Should().BeTrue();
        cancelled.IsSuccess.Should().BeTrue();
        refused.IsSuccess.Should().BeFalse();
        refused.Error.Code.Should().Be("knowledge.dataset_not_found");
        ingestion.Cancelled.Should().HaveCount(2).And.OnlyContain(item => item.Workspace == _workspace && item.Request.DocumentIds.SequenceEqual(documents));
    }

    [Fact]
    public void A_test_runs_sample__is_read_into_its_hand_off__and_one_without_a_field_is_refused()
    {
        var document = DocumentId.New();
        var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
        var complete = JsonSerializer.SerializeToElement(new { document = document.ToString(), source = "ws/tmp/sample.txt", fileName = "sample.txt", mediaType = "text/plain", sizeBytes = 12, contentHash = "abc" });
        var unsized = JsonSerializer.SerializeToElement(new { document = document.ToString(), source = "ws/tmp/sample.txt", fileName = "sample.txt", mediaType = "text/plain", contentHash = "abc" });
        var nameless = JsonSerializer.SerializeToElement(new { document = document.ToString(), source = "ws/tmp/sample.txt", fileName = 7, mediaType = "text/plain", contentHash = "abc" });

        var handoff = PipelineTestSample.Read(complete, now);
        var read = () => PipelineTestSample.Read(nameless, now);

        handoff.Document.Should().Be(document);
        (handoff.FileName, handoff.MediaType, handoff.SizeBytes, handoff.ContentHash, handoff.StartedAt, handoff.Test).Should().Be(("sample.txt", "text/plain", 12L, "abc", (DateTimeOffset?)now, true));
        PipelineTestSample.Read(unsized, now).SizeBytes.Should().Be(0);
        read.Should().Throw<PermanentPortException>().WithMessage("The test run's sample has no fileName.");
    }

    private sealed class ScriptedIngestion : IIngestionService
    {
        public Result<IReadOnlyList<IngestionRunDto>> StartAnswer { get; set; } = Result.Success<IReadOnlyList<IngestionRunDto>>([]);

        public Result<IngestionCancelResponse> CancelAnswer { get; set; } = new IngestionCancelResponse(1);

        public List<(DatasetId Dataset, IngestionDocumentsRequest Request, string Trigger, WorkspaceId? Workspace)> Started { get; } = [];

        public List<(DatasetId Dataset, IngestionDocumentsRequest Request, WorkspaceId? Workspace)> Cancelled { get; } = [];

        public Task<Result<IReadOnlyList<IngestionRunDto>>> StartAsync(DatasetId dataset, IngestionDocumentsRequest request, string trigger, CancellationToken cancellationToken)
        {
            Started.Add((dataset, request, trigger, PrismRag.Infrastructure.Tenancy.WorkspaceScope.CurrentWorkspace));
            return Task.FromResult(StartAnswer);
        }

        public Task<Result<ReapplyResponse>> ReapplyAsync(DatasetId dataset, ReapplyRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<IngestionCancelResponse>> CancelAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken)
        {
            Cancelled.Add((dataset, request, PrismRag.Infrastructure.Tenancy.WorkspaceScope.CurrentWorkspace));
            return Task.FromResult(CancelAnswer);
        }

        public Task<Result<IReadOnlyList<IngestionRunDto>>> RetryAsync(DatasetId dataset, IngestionDocumentsRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

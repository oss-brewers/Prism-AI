using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Unit")]
public sealed class IngestionPartsTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Queued")]
    [InlineData("Running")]
    [InlineData("Succeeded")]
    [InlineData("Failed")]
    [InlineData("Cancelled")]
    public void A_runs_state__puts_the_same_state_on_its_document(string state) =>
        IngestionRecorder.Mirrored(Enum.Parse<IngestionRunStatus>(state)).Should().Be(Enum.Parse<DocumentIngestionStatus>(state));

    [Fact]
    public void The_built_in_catalogue__names_and_resolves_the_pipeline_of_a_template__and_nothing_for_one_without()
    {
        var catalog = new BuiltInPipelineCatalog();
        var general = EffectiveConfiguration.From(Modes.General());

        catalog.RefFor(general).Should().Be("builtin:general");
        catalog.Resolve(general)!.Nodes.Should().Contain(node => node.Type == "parser");
        catalog.RefFor(EffectiveConfiguration.From(Modes.General() with { Template = "qa" })).Should().Be("builtin:qa");
        catalog.Resolve(EffectiveConfiguration.From(Modes.General() with { Template = "unknown" })).Should().BeNull();
        PipelineDefinitionSource.DefinitionOf(Guid.Empty).Should().Be("ingestion:00000000-0000-0000-0000-000000000000");
    }
    [Fact]
    public void The_log_retention_setting__takes_between_one_and_3650_days()
    {
        var validate = IngestionSettings.LogRetentionDays.Validate!;

        validate(30).Should().BeNull();
        validate(0).Should().Contain("between 1 and 3650");
        validate(3651).Should().NotBeNull();
        IngestionSettings.LogRetentionDays.Default.Should().Be(30);
    }

    [Fact]
    public async Task The_hub__gives_a_change_only_to_the_streams_of_its_workspace_and_dataset()
    {
        var hub = new IngestionProgressHub();
        var workspace = WorkspaceId.New();
        var dataset = DatasetId.New();
        using var mine = hub.Listen(workspace, dataset);
        using var otherDataset = hub.Listen(workspace, DatasetId.New());
        using var otherWorkspace = hub.Listen(WorkspaceId.New(), dataset);
        var run = IngestionViews.ToDto(IngestionRun.Queue(Guid.CreateVersion7(), workspace, dataset, DocumentId.New(), "manual", "builtin:general", "hash", 1, _now));

        hub.Deliver(new IngestionProgress(workspace, run));

        (await mine.Reader.ReadAsync(TestContext.Current.CancellationToken)).Id.Should().Be(run.Id);
        otherDataset.Reader.TryRead(out _).Should().BeFalse();
        otherWorkspace.Reader.TryRead(out _).Should().BeFalse();
    }

    [Fact]
    public async Task The_relay__passes_readable_progress_on__and_skips_an_event_it_cannot_read()
    {
        var bus = new InMemoryEventBus();
        var hub = new IngestionProgressHub();
        var workspace = WorkspaceId.New();
        var dataset = DatasetId.New();
        using var listener = hub.Listen(workspace, dataset);
        var services = new ServiceCollection().AddSingleton<IEventBus>(bus).BuildServiceProvider();
        var relay = new IngestionProgressRelay(services, hub, NullLogger<IngestionProgressRelay>.Instance);
        await relay.StartAsync(TestContext.Current.CancellationToken);
        var run = IngestionViews.ToDto(IngestionRun.Queue(Guid.CreateVersion7(), workspace, dataset, DocumentId.New(), "manual", "builtin:general", "hash", 1, _now));

        await bus.PublishAsync(new IntegrationEvent { Id = "1", Type = IngestionProgress.EventType, OccurredAt = _now, Payload = "{not json", Workspace = workspace }, TestContext.Current.CancellationToken);
        await bus.PublishAsync(new IntegrationEvent { Id = "2", Type = "other.event", OccurredAt = _now, Payload = "{}", Workspace = workspace }, TestContext.Current.CancellationToken);
        await bus.PublishAsync(new IntegrationEvent { Id = "3", Type = IngestionProgress.EventType, OccurredAt = _now, Payload = JsonSerializer.Serialize(new IngestionProgress(workspace, run), JsonSerializerOptions.Web), Workspace = workspace }, TestContext.Current.CancellationToken);
        var delivered = await listener.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await relay.StopAsync(TestContext.Current.CancellationToken);

        delivered.Id.Should().Be(run.Id);
        listener.Reader.TryRead(out _).Should().BeFalse();
    }

    [Fact]
    public void A_run__refuses_to_begin_once_it_ended__and_a_stage_reported_only_by_its_end_is_recorded()
    {
        var run = IngestionRun.Queue(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 1, _now);
        run.RequestCancel(_now);

        run.Begin(RunId.New(), "r", "h", _now).IsFailure.Should().BeTrue();

        var other = IngestionRun.Queue(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 1, _now);
        other.Begin(RunId.New(), "r", "h", _now);
        other.StageFailed("parse", "gone", 3, _now);
        other.StageCompleted("chunk", 2, 0, _now);
        other.Stages.Select(stage => (stage.Stage, stage.Status)).Should().Equal(("parse", StageRunStatus.Failed), ("chunk", StageRunStatus.Succeeded));
        other.Progress.Should().Be(0, "a pipeline of no stages has no share to show");
    }

    [Fact]
    public void A_failure_without_its_reason__is_published_as_a_failed_run()
    {
        var ended = new IngestionRunEnded(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), IngestionRunStatus.Failed, "parse", null, 1, _now);
        var cancelled = ended with { Status = IngestionRunStatus.Cancelled };

        var published = new IngestionEventMapper().Map(ended).Should().ContainSingle().Subject;

        ((DocumentIngestionFailed)published.Payload).Error.Should().Be("The run failed.");
        new IngestionEventMapper().Map(cancelled).Should().BeEmpty();
    }
}

[Trait("Category", "Component")]
public sealed class IngestionServiceEdgeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Starts_of_one_document_at_once__let_exactly_one_through()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var document = harness.Documents.Add(harness.Dataset, "ok");

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => harness.InAsync(services =>
            services.GetRequiredService<IIngestionService>().StartAsync(harness.Dataset, new IngestionDocumentsRequest([document.Id]), IngestionTriggers.Manual, Cancellation))));

        results.Count(result => result.IsSuccess).Should().Be(1);
        results.Where(result => result.IsFailure).Should().OnlyContain(result => result.Error.Code == IngestionErrorCodes.RunInProgress);
        (await IngestionServer.CountAsync(harness.Database, "SELECT count(*) FROM ingestion_runs")).Should().Be(1);
    }

    [Fact]
    public async Task A_run_that_ended_while_its_worker_held_it__is_read_again__and_the_workers_change_dropped()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();
        var document = (await harness.RunAsync(run)).DocumentId;

        var status = await harness.InAsync(async services =>
        {
            var recorder = services.GetRequiredService<IngestionRecorder>();
            var held = await recorder.Context.Runs.Include(candidate => candidate.Stages).SingleAsync(candidate => candidate.Id == run, Cancellation);
            await harness.InAsync(other => other.GetRequiredService<IIngestionService>().CancelAsync(harness.Dataset, new IngestionDocumentsRequest([document]), Cancellation));
            held.Begin(RunId.New(), "builtin:general", "hash", TimeProvider.System.GetUtcNow());
            await recorder.SaveAsync(held, null, Cancellation);
            return held.Status;
        });

        status.Should().Be(IngestionRunStatus.Cancelled);
        (await harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Cancelled);
    }

    [Fact]
    public async Task A_queued_state_mirrored_after_its_run_moved_on__leaves_the_document_as_the_run_left_it()
    {
        // Journey J7 found a document of a rebuilt dataset left queued: its job was leased and ran to the end before the
        // start mirrored the queued state of its batch on it.
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();
        await harness.HandleAsync(run);
        var ended = await harness.RunAsync(run);
        ended.Status.Should().Be(IngestionRunStatus.Succeeded);
        harness.Documents.StatusOf(ended.DocumentId).Should().Be(DocumentIngestionStatus.Succeeded);

        await harness.InAsync(async services =>
        {
            var recorder = services.GetRequiredService<IngestionRecorder>();
            var late = await recorder.Context.Runs.SingleAsync(candidate => candidate.Id == run, Cancellation);
            await recorder.SaveAsync(late, DocumentIngestionStatus.Queued, Cancellation);
            return true;
        });

        harness.Documents.StatusOf(ended.DocumentId).Should().Be(DocumentIngestionStatus.Succeeded);
    }

    [Fact]
    public async Task A_run_that_ends_while_its_queued_state_is_on_its_way__is_mirrored_again_over_it()
    {
        // D-R1-54: the run is still queued when the recorder looks, and a worker ends it before the queued state lands.
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();
        var document = (await harness.RunAsync(run)).DocumentId;
        harness.Documents.OnStatus = async (_, status) =>
        {
            if (status == DocumentIngestionStatus.Queued)
            {
                harness.Documents.OnStatus = null;
                await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET status = 'succeeded' WHERE id = @run", ("run", run));
            }
        };

        await harness.InAsync(async services =>
        {
            var recorder = services.GetRequiredService<IngestionRecorder>();
            var queued = await recorder.Context.Runs.SingleAsync(candidate => candidate.Id == run, Cancellation);
            await recorder.SaveAsync(queued, DocumentIngestionStatus.Queued, Cancellation);
            return true;
        });

        harness.Documents.StatusOf(document).Should().Be(DocumentIngestionStatus.Succeeded);
    }

    [Fact]
    public async Task A_run_marked_running_without_a_workflow_run__begins_again()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();
        await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET status = 'running' WHERE id = @run", ("run", run));

        var outcome = await harness.HandleAsync(run);

        outcome.Should().Be(PrismRag.Infrastructure.Jobs.JobOutcome.Completed);
        (await harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Succeeded);
    }

    [Fact]
    public async Task The_log__pages_by_cursor_with_its_total__and_filters_until_a_date()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        await harness.StartAsync("ok", "ok", "ok");

        var (first, second, until) = await harness.InAsync(async services =>
        {
            var queries = services.GetRequiredService<IngestionQueries>();
            var page = (await queries.ListAsync(harness.Dataset, null, null, null, activeOnly: false, new PrismRag.Infrastructure.Api.PageRequest(2, null, [], new Dictionary<string, string>(), true), Cancellation)).Value;
            var next = (await queries.ListAsync(harness.Dataset, null, null, null, activeOnly: false, new PrismRag.Infrastructure.Api.PageRequest(2, page.NextCursor, [], new Dictionary<string, string>(), false), Cancellation)).Value;
            var before = (await queries.ListAsync(harness.Dataset, null, null, TimeProvider.System.GetUtcNow().AddDays(-1), activeOnly: false, new PrismRag.Infrastructure.Api.PageRequest(20, null, [], new Dictionary<string, string>(), false), Cancellation)).Value;
            return (page, next, before);
        });

        first.Items.Should().HaveCount(2);
        first.Total.Should().Be(3);
        first.NextCursor.Should().NotBeNull();
        second.Items.Should().ContainSingle();
        second.NextCursor.Should().BeNull();
        until.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Reactions_to_uploads_and_deletions__leave_alone_what_is_not_theirs()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var document = harness.Documents.Add(harness.Dataset, "ok");
        await harness.InAsync(services => services.GetRequiredService<IIngestionService>().StartAsync(harness.Dataset, new IngestionDocumentsRequest([document.Id]), IngestionTriggers.Manual, Cancellation));

        var results = await harness.InAsync(async services =>
        {
            var ingestion = services.GetRequiredService<IIngestionService>();
            var upload = new AutoParseOnUpload(ingestion);
            var delete = new CancelOnDelete(ingestion);
            return new[]
            {
                await upload.HandleAsync(new DocumentsUploaded(harness.Workspace, harness.Dataset, [document.Id], AutoParse: false), null!, Cancellation),
                await upload.HandleAsync(new DocumentsUploaded(harness.Workspace, harness.Dataset, [], AutoParse: true), null!, Cancellation),
                await upload.HandleAsync(new DocumentsUploaded(harness.Workspace, harness.Dataset, [document.Id], AutoParse: true), null!, Cancellation),
                await delete.HandleAsync(new DocumentsDeleted(harness.Workspace, harness.Dataset, []), null!, Cancellation),
            };
        });

        results.Should().OnlyContain(result => result.IsSuccess, "a document that already has a run is left as it is");
        (await IngestionServer.CountAsync(harness.Database, "SELECT count(*) FROM ingestion_runs")).Should().Be(1);
    }

    [Fact]
    public async Task The_retention_job__prunes_at_its_interval_on_the_scheduler__and_not_elsewhere()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();
        await IngestionServer.ScalarAsync(harness.Database, "INSERT INTO ingestion_messages (run_id, at, workspace_id, level, text) SELECT id, now() - interval '40 days', workspace_id, 'info', 'old' FROM ingestion_runs");
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        var options = new IngestionLogRetentionOptions { Interval = TimeSpan.FromMinutes(5) };
        var scheduler = new RoleGate(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = "scheduler" }).Build(), HostKind.Worker));
        using var elsewhere = new IngestionLogRetentionJob(harness.Provider.GetRequiredService<IServiceScopeFactory>(), harness.Provider.GetRequiredService<SystemScope>(), harness.Provider.GetRequiredService<PrismRag.Abstractions.Operations.ISettings>(), options, clock, NullLogger<IngestionLogRetentionJob>.Instance);
        using var here = new IngestionLogRetentionJob(harness.Provider.GetRequiredService<IServiceScopeFactory>(), harness.Provider.GetRequiredService<SystemScope>(), harness.Provider.GetRequiredService<PrismRag.Abstractions.Operations.ISettings>(), options, clock, NullLogger<IngestionLogRetentionJob>.Instance, scheduler);

        await elsewhere.StartAsync(Cancellation);
        await elsewhere.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Cancellation);
        await here.StartAsync(Cancellation);
        await Eventually.BecomesTrueAsync(
            async () =>
            {
                clock.Advance(options.Interval);
                return await IngestionServer.CountAsync(harness.Database, "SELECT count(*) FROM ingestion_messages WHERE text = 'old'") == 0;
            },
            "a pass deletes the old message",
            cancellationToken: Cancellation);
        await here.StopAsync(Cancellation);

        (await harness.MessagesAsync(run)).Should().Contain("Queued (manual).");
    }
}

[Trait("Category", "Component")]
public sealed class IngestionRequestTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_cancel_or_retry_naming_no_documents__or_too_many__is_refused()
    {
        await using var harness = await IngestionHarness.CreateAsync();

        var results = await harness.InAsync(async services =>
        {
            var ingestion = services.GetRequiredService<IIngestionService>();
            var tooMany = new IngestionDocumentsRequest([.. Enumerable.Range(0, IngestionDocumentsRequest.MaximumDocuments + 1).Select(_ => DocumentId.New())]);
            return new[]
            {
                (await ingestion.CancelAsync(harness.Dataset, new IngestionDocumentsRequest([]), Cancellation)).IsFailure,
                (await ingestion.RetryAsync(harness.Dataset, new IngestionDocumentsRequest([]), Cancellation)).IsFailure,
                (await ingestion.StartAsync(harness.Dataset, tooMany, IngestionTriggers.Manual, Cancellation)).IsFailure,
                (await ingestion.StartAsync(harness.Dataset, null!, IngestionTriggers.Manual, Cancellation)).IsFailure,
            };
        });

        results.Should().OnlyContain(failed => failed);
    }

    [Fact]
    public async Task A_message_longer_than_the_log_keeps__is_cut__and_a_running_stage_is_shown_as_running()
    {
        await using var harness = await IngestionHarness.CreateAsync();
        var run = (await harness.StartAsync("ok")).Single();

        await harness.InAsync(async services =>
        {
            var recorder = services.GetRequiredService<IngestionRecorder>();
            var held = await recorder.Context.Runs.Include(candidate => candidate.Stages).SingleAsync(candidate => candidate.Id == run, Cancellation);
            held.Begin(RunId.New(), "builtin:general", "hash", TimeProvider.System.GetUtcNow());
            held.StageStarted("parse", TimeProvider.System.GetUtcNow());
            recorder.Log(held, "info", "parse", new string('x', 5_000), TimeProvider.System.GetUtcNow());
            await recorder.SaveAsync(held, null, Cancellation);
            return 0;
        });
        var detail = await harness.InAsync(services => services.GetRequiredService<IngestionQueries>().GetAsync(run, Cancellation));

        detail.Value.Messages.Should().Contain(message => message.Text.Length == 2000);
        detail.Value.Stages.Single().Status.Should().Be("running");
        detail.Value.Run.Status.Should().Be("running");
    }
}

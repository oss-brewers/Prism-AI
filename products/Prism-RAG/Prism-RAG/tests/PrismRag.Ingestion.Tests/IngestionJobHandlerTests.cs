using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;
using PrismRag.Knowledge.Contracts;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Ingestion.Tests;

[Trait("Category", "Component")]
public sealed class IngestionJobHandlerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_success__marks_the_run_and_the_document_succeeded__and_publishes_that_the_document_was_ingested(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("ok")).Single();

        var outcome = await harness.HandleAsync(run);
        var done = await harness.RunAsync(run);
        var messages = await harness.MessagesAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        done.Status.Should().Be(IngestionRunStatus.Succeeded);
        done.Progress.Should().Be(100);
        done.Attempt.Should().Be(1);
        done.WorkflowRunId.Should().NotBeNull();
        done.Stages.Select(stage => (stage.Stage, stage.Status)).Should().Equal(("begin", StageRunStatus.Succeeded), ("parse", StageRunStatus.Succeeded), ("chunk", StageRunStatus.Succeeded), ("index", StageRunStatus.Succeeded));
        harness.Documents.Changes.Select(change => change.Status).Should().Equal(DocumentIngestionStatus.Queued, DocumentIngestionStatus.Running, DocumentIngestionStatus.Succeeded);
        (await harness.OutboxAsync(DocumentIngested.EventType)).Should().Be(1);
        messages.Should().StartWith("Queued (manual).").And.EndWith("Succeeded.").And.Contain(message => message.StartsWith("Parse finished in ", StringComparison.Ordinal));
        messages.Should().NotContain(message => message.Contains("report.txt", StringComparison.Ordinal), "a message names no document content");
        (await harness.HandleAsync(run)).Should().Be(JobOutcome.Completed, "a run that has ended is done again as nothing");
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_failure_that_may_pass__is_retried_by_the_policy__then_fails_the_run_on_the_last_attempt(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("transient")).Single();

        var first = await harness.HandleAsync(run, attempt: 1, maximumAttempts: 2);
        var between = await harness.RunAsync(run);
        var last = await harness.HandleAsync(run, attempt: 2, maximumAttempts: 2);
        var failed = await harness.RunAsync(run);

        first.Should().BeOfType<RetryJobOutcome>().Which.Reason.Should().Contain("not reachable");
        between.Status.Should().Be(IngestionRunStatus.Queued);
        last.Should().Be(JobOutcome.Completed);
        failed.Status.Should().Be(IngestionRunStatus.Failed);
        failed.Attempt.Should().Be(2);
        failed.Stage.Should().Be("parse");
        harness.Log.Count("parse").Should().Be(2);
        (await harness.OutboxAsync(DocumentIngestionFailed.EventType)).Should().Be(1);
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_permanent_failure__fails_the_run_with_its_stage_and_message(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("permanent")).Single();

        var outcome = await harness.HandleAsync(run);
        var failed = await harness.RunAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        failed.Status.Should().Be(IngestionRunStatus.Failed);
        failed.Stage.Should().Be("parse");
        failed.Error.Should().Contain("The file is damaged.");
        failed.Stages.Single(stage => stage.Stage == "parse").Should().BeEquivalentTo(new { Status = StageRunStatus.Failed, Error = "The file is damaged." }, options => options.ExcludingMissingMembers());
        harness.Log.Count("chunk").Should().Be(0);
        harness.Documents.StatusOf(failed.DocumentId).Should().Be(DocumentIngestionStatus.Failed);
        (await harness.MessagesAsync(run)).Should().Contain("Parse failed: The file is damaged.");
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_cancel__stops_a_running_run_within_seconds__and_leaves_the_previous_generation_active(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var document = harness.Documents.Add(harness.Dataset, "gated-cancel", activeGeneration: 3);
        var run = (await harness.InAsync(services => services.GetRequiredService<IIngestionService>().StartAsync(harness.Dataset, new IngestionDocumentsRequest([document.Id]), IngestionTriggers.Manual, Cancellation))).Value.Single().Id;

        var handling = harness.HandleAsync(run);
        await harness.Log.EnteredAsync("gated-cancel");
        var cancelled = await harness.InAsync(services => services.GetRequiredService<IIngestionService>().CancelAsync(harness.Dataset, new IngestionDocumentsRequest([document.Id]), Cancellation));
        var outcome = await handling.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        var ended = await harness.RunAsync(run);

        cancelled.Value.Cancelled.Should().Be(1);
        outcome.Should().Be(JobOutcome.Cancelled);
        ended.Status.Should().Be(IngestionRunStatus.Cancelled);
        ended.TargetGeneration.Should().Be(4);
        harness.Documents.StatusOf(document.Id).Should().Be(DocumentIngestionStatus.Cancelled);
        (await harness.Documents.FindAsync(document.Id, Cancellation))!.ActiveGeneration.Should().Be(3, "the run built nothing that search uses");
        harness.Log.Count("chunk").Should().Be(0);
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_cancel_flag__seen_by_the_watcher__stops_the_run_too(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("gated-flag")).Single();

        var handling = harness.HandleAsync(run);
        await harness.Log.EnteredAsync("gated-flag");
        await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET cancel_requested = true WHERE id = @run", ("run", run));
        var outcome = await handling.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

        outcome.Should().Be(JobOutcome.Cancelled);
        (await harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Cancelled);
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_host_stopping_mid_run__gives_the_job_back__and_leaves_the_run_running_for_the_next_worker(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("gated-stop")).Single();
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        var handling = harness.HandleAsync(run, stopping.Token);
        await harness.Log.EnteredAsync("gated-stop");
        await stopping.CancelAsync();
        var act = () => handling.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);

        await act.Should().ThrowAsync<OperationCanceledException>("the worker gives the job back when its host stops (WP-9.12)");
        var left = await harness.RunAsync(run);
        left.Status.Should().Be(IngestionRunStatus.Running, "the run is neither failed nor cancelled by a host that stops");
        left.WorkflowRunId.Should().NotBeNull("the next worker carries the workflow run on");
        harness.Documents.StatusOf(left.DocumentId).Should().Be(DocumentIngestionStatus.Running);
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_run_cancelled_before_it_began__or_whose_document_was_deleted__ends_without_running(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var runs = await harness.StartAsync("ok", "ok");
        var deleted = (await harness.RunAsync(runs[1])).DocumentId;
        await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET cancel_requested = true WHERE id = @run", ("run", runs[0]));
        harness.Documents.Remove(deleted);

        var outcomes = new[] { await harness.HandleAsync(runs[0]), await harness.HandleAsync(runs[1]) };

        outcomes.Should().AllBeEquivalentTo(JobOutcome.Cancelled);
        harness.Log.Calls.Should().BeEmpty();
        (await harness.MessagesAsync(runs[1])).Should().Contain("The document was deleted.");
        (await harness.HandleAsync(Guid.CreateVersion7())).Should().Be(JobOutcome.Completed, "a run that does not exist is nothing to do");
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_pipeline_that_does_not_exist__fails_the_run(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("unknown-template")).Single();

        var outcome = await harness.HandleAsync(run);
        var failed = await harness.RunAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        failed.Status.Should().Be(IngestionRunStatus.Failed);
        failed.Error.Should().Contain("no definition");
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task The_lease__is_renewed_while_a_long_stage_runs__so_the_job_runs_once(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(new Dictionary<string, string?>
        {
            [IngestionEngineOptions.Key] = engine,
            ["Prism:Rag:Host:Roles"] = "ingestion",
            ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "1",
            ["Prism:Rag:Jobs:Queues:ingestion:VisibilityTimeout"] = "00:00:01.500",
        });
        var queue = harness.Provider.GetRequiredService<IJobQueue>();
        var worker = harness.Provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<JobWorker>().Single();
        var run = (await harness.StartAsync("gated-lease")).Single();
        await queue.EnqueueAsync(IngestionJob.Envelope(harness.Workspace, run, PrismRag.SharedKernel.Ids.IdFactory.System), null, Cancellation);

        await worker.StartAsync(Cancellation);
        await harness.Log.EnteredAsync("gated-lease");
        await Task.Delay(TimeSpan.FromSeconds(4), Cancellation);
        harness.Log.Release("gated-lease");
        await Eventually.BecomesTrueAsync(async () => (await harness.RunAsync(run)).Status == IngestionRunStatus.Succeeded, "the run succeeds", cancellationToken: Cancellation);
        await worker.StopAsync(Cancellation);

        harness.Log.Count("parse").Should().Be(1, "the lease outlived its timeout, so no other lease of the job began");
    }
}

[Trait("Category", "Component")]
public sealed class IngestionResumeTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    [Fact]
    public async Task A_run_whose_worker_was_lost__goes_on_with_its_workflow_run()
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(IngestionEngineOptions.Workflow));
        var run = (await harness.StartAsync("ok")).Single();
        await harness.HandleAsync(run);
        await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET status = 'running' WHERE id = @run", ("run", run));

        var outcome = await harness.HandleAsync(run, attempt: 2);
        var again = await harness.RunAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        again.Status.Should().Be(IngestionRunStatus.Succeeded);
        again.Attempt.Should().Be(1, "the workflow run it had was followed to its end, not started again");
        harness.Log.Count("parse").Should().Be(1);
    }

    [Fact]
    public async Task A_run_whose_worker_was_lost__on_the_stage_runner__runs_its_stages_again_as_a_new_attempt()
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(IngestionEngineOptions.Stages));
        var run = (await harness.StartAsync("ok")).Single();
        await harness.HandleAsync(run);
        await IngestionServer.ScalarAsync(harness.Database, "UPDATE ingestion_runs SET status = 'running' WHERE id = @run", ("run", run));

        var outcome = await harness.HandleAsync(run, attempt: 2);
        var again = await harness.RunAsync(run);

        outcome.Should().Be(JobOutcome.Completed);
        again.Status.Should().Be(IngestionRunStatus.Succeeded);
        again.Attempt.Should().Be(2, "the stages run again; those whose results are stored find them (ResumeTests)");
        harness.Log.Count("parse").Should().Be(2);
    }

    [Theory]
    [InlineData(IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Workflow)]
    public async Task A_retry__runs_the_failed_run_again_as_itself__with_its_attempt_counted_and_its_history_kept(string engine)
    {
        await using var harness = await IngestionHarness.CreateAsync(Engines.Of(engine));
        var run = (await harness.StartAsync("permanent")).Single();
        await harness.HandleAsync(run);
        var document = (await harness.RunAsync(run)).DocumentId;

        var retried = await harness.InAsync(services => services.GetRequiredService<IIngestionService>().RetryAsync(harness.Dataset, new IngestionDocumentsRequest([document]), Cancellation));
        await harness.HandleAsync(run);
        var again = await harness.RunAsync(run);

        retried.Value.Should().ContainSingle().Which.Id.Should().Be(run, "a retry is the run itself, not a new one");
        again.Attempt.Should().Be(2);
        again.Stages.Count(stage => stage.Stage == "parse").Should().Be(2, "each attempt keeps its stages");
        (await IngestionServer.CountAsync(harness.Database, "SELECT count(*) FROM ingestion_runs")).Should().Be(1);
        (await harness.MessagesAsync(run)).Should().Contain("Retry queued.");
    }
}

/// <summary>The harness settings that choose the ingestion engine.</summary>
internal static class Engines
{
    public static IReadOnlyDictionary<string, string?> Of(string engine) => new Dictionary<string, string?> { [IngestionEngineOptions.Key] = engine };
}

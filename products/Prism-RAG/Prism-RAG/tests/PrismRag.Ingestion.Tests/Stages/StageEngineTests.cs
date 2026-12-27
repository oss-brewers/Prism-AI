using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;

namespace PrismRag.Ingestion.Tests.Stages;

/// <summary>
/// The stage runner with the module's own stages (C1.4): a run stopped after any stage resumes at the next without doing
/// a stored stage again, and a second run finds the first's stage results under the same keys.
/// </summary>
[Trait("Category", "Component")]
public sealed class ResumeTests
{
    [Theory]
    [InlineData(IngestionStageTypes.Begin)]
    [InlineData(IngestionStageTypes.Parser)]
    [InlineData(IngestionStageTypes.TokenChunker)]
    [InlineData(IngestionStageTypes.Transformer)]
    public async Task A_run_stopped_after_a_stage__resumes__and_repeats_no_parse__chunking_or_model_call(string stoppedAfter)
    {
        var stops = new StopAfter(stoppedAfter);
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.AddSingleton<IIngestionStage>(stops.Wrap(services)));
        var document = await stages.DocumentAsync("one\ntwo\nthree\n");

        var (run, first) = await stages.IngestAsync(document);
        var second = await stages.Harness.HandleAsync(run, attempt: 2);
        var ended = await stages.Harness.RunAsync(run);
        var lastAttempt = ended.Stages.Skip(ended.Stages.ToList().FindLastIndex(stage => stage.Stage == IngestionStages.Begin)).ToList();

        first.Should().BeOfType<RetryJobOutcome>("the stop is a failure that may pass");
        second.Should().Be(JobOutcome.Completed);
        ended.Status.Should().Be(IngestionRunStatus.Succeeded);
        stages.Parser.Parses.Should().Be(1, "the parsed document of the first attempt is found, and parsing is where a document's model calls are made");
        stages.Chunker.Runs.Should().Be(1, "the chunks of the first attempt are found");
        (await stages.RecordsAsync(document.Id)).Should().HaveCount(3);
        if (stoppedAfter != IngestionStageTypes.Begin)
        {
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Parse).Should().BeEquivalentTo(new { Status = StageRunStatus.Skipped }, options => options.ExcludingMissingMembers());
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Parse).StageKey.Should().HaveLength(64);
        }

        if (stoppedAfter is IngestionStageTypes.TokenChunker or IngestionStageTypes.Transformer)
        {
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Chunk).Status.Should().Be(StageRunStatus.Skipped);
        }
    }

    [Fact]
    public async Task No_type_of_the_workflow_engine_is_on_the_stack_while_a_built_in_pipeline_runs()
    {
        var probe = new StackProbe();
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.AddSingleton<IIngestionStage>(probe));
        var document = await stages.DocumentAsync("one\ntwo\n");

        var (_, outcome) = await stages.IngestAsync(document);

        outcome.Should().Be(JobOutcome.Completed);
        probe.Assemblies.Should().NotBeEmpty();
        probe.Assemblies.Should().NotContain(name => name == "PrismRag.AI" || name.StartsWith("Microsoft.Agents.AI", StringComparison.Ordinal));
    }

    /// <summary>Wraps the module's stage of a node type, and stops the run once, as a lost worker would, after it ran.</summary>
    private sealed class StopAfter(string nodeType)
    {
        private int _stopped;

        public IIngestionStage Wrap(IServiceCollection services) =>
            new Stopping(this, Module(services).Single(stage => stage.NodeType == nodeType));

        private static IEnumerable<IIngestionStage> Module(IServiceCollection services) =>
            services.Where(descriptor => descriptor.ServiceType == typeof(IIngestionStage) && descriptor.ImplementationInstance is IIngestionStage)
                .Select(descriptor => (IIngestionStage)descriptor.ImplementationInstance!);

        private sealed class Stopping(StopAfter owner, IIngestionStage inner) : IIngestionStage
        {
            public string NodeType => inner.NodeType;

            public async ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken)
            {
                var outcome = await inner.RunAsync(execution, cancellationToken);
                return Interlocked.Exchange(ref owner._stopped, 1) == 0 ? throw new TransientPortException("The worker was lost.") : outcome;
            }
        }
    }

    /// <summary>The module's parse stage, which records the assemblies on the stack while it runs.</summary>
    private sealed class StackProbe : IIngestionStage
    {
        private readonly ParseStage _inner = new();

        public List<string> Assemblies { get; } = [];

        public string NodeType => IngestionStageTypes.Parser;

        public ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken)
        {
            Assemblies.AddRange(new StackTrace().GetFrames().Select(frame => frame.GetMethod()?.DeclaringType?.Assembly.GetName().Name).OfType<string>());
            return _inner.RunAsync(execution, cancellationToken);
        }
    }
}

/// <summary>A stage's result is stored under its key (C1.4): a second run of the same content and settings finds it, and records the same key.</summary>
[Trait("Category", "Component")]
public sealed class StageKeyTests
{
    [Fact]
    public async Task A_second_run__finds_the_stage_results_of_the_first__under_the_same_keys()
    {
        await using var stages = await StageHarness.CreateAsync(realIndexer: true);
        var document = await stages.DocumentAsync("alpha\nbeta\n");

        var (first, before) = await stages.IngestAsync(document);
        var (second, after) = await stages.IngestAsync(document, trigger: PrismRag.Ingestion.Contracts.IngestionTriggers.Manual);
        var firstRun = await stages.Harness.RunAsync(first);
        var secondRun = await stages.Harness.RunAsync(second);

        before.Should().Be(JobOutcome.Completed);
        after.Should().Be(JobOutcome.Completed);
        stages.Parser.Parses.Should().Be(1, "the parsed document of the first run is found");
        stages.Chunker.Runs.Should().Be(1, "the chunks of the first run are found");
        secondRun.Status.Should().Be(IngestionRunStatus.Succeeded);
        foreach (var stage in new[] { "parse", "chunk" })
        {
            var key = firstRun.Stages.Single(run => run.Stage == stage).StageKey;
            key.Should().NotBeNullOrEmpty();
            secondRun.Stages.Single(run => run.Stage == stage).Should().BeEquivalentTo(new { StageKey = key, Status = StageRunStatus.Skipped }, options => options.ExcludingMissingMembers());
        }
    }
}

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Errors;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Ingestion.Stages;

namespace PrismRag.Ingestion.Tests.Stages;

/// <summary>
/// The stage runner with the module's own stages (C1.4): a run stopped after any stage resumes at the next without doing
/// a stored stage again, and the stage results the workflow engine wrote are found by the runner.
/// </summary>
[Trait("Category", "Component")]
public sealed class ResumeTests
{
    [Theory]
    [InlineData(PipelineNodeTypes.Begin)]
    [InlineData(PipelineNodeTypes.Parser)]
    [InlineData(PipelineNodeTypes.TokenChunker)]
    [InlineData(PipelineNodeTypes.Transformer)]
    public async Task A_run_stopped_after_a_stage__resumes__and_repeats_no_parse__chunking_or_model_call(string stoppedAfter)
    {
        var stops = new StopAfter(stoppedAfter);
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, settings: Engines.Of(IngestionEngineOptions.Stages), configure: services => services.AddSingleton<IIngestionStage>(stops.Wrap(services)));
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
        if (stoppedAfter != PipelineNodeTypes.Begin)
        {
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Parse).Should().BeEquivalentTo(new { Status = StageRunStatus.Skipped }, options => options.ExcludingMissingMembers());
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Parse).StageKey.Should().HaveLength(64);
        }

        if (stoppedAfter is PipelineNodeTypes.TokenChunker or PipelineNodeTypes.Transformer)
        {
            lastAttempt.Single(stage => stage.Stage == IngestionStages.Chunk).Status.Should().Be(StageRunStatus.Skipped);
        }
    }

    [Fact]
    public async Task No_type_of_the_workflow_engine_is_on_the_stack_while_a_built_in_pipeline_runs()
    {
        var probe = new StackProbe();
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, settings: Engines.Of(IngestionEngineOptions.Stages), configure: services => services.AddSingleton<IIngestionStage>(probe));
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
        private readonly ParserNodeFactory.ParseStage _inner = new();

        public List<string> Assemblies { get; } = [];

        public string NodeType => PipelineNodeTypes.Parser;

        public ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken)
        {
            Assemblies.AddRange(new StackTrace().GetFrames().Select(frame => frame.GetMethod()?.DeclaringType?.Assembly.GetName().Name).OfType<string>());
            return _inner.RunAsync(execution, cancellationToken);
        }
    }
}

/// <summary>The stage results of one engine are found by the other (C1.4): both run the same stages with the same keys.</summary>
[Trait("Category", "Component")]
public sealed class StageKeyTests
{
    [Theory]
    [InlineData(IngestionEngineOptions.Workflow, IngestionEngineOptions.Stages)]
    [InlineData(IngestionEngineOptions.Stages, IngestionEngineOptions.Workflow)]
    public async Task A_stage_result_written_by_one_engine__is_found_by_the_other(string first, string second)
    {
        var engine = new IngestionEngineOptions { Engine = first };
        await using var stages = await StageHarness.CreateAsync(realIndexer: true, configure: services => services.Replace(ServiceDescriptor.Transient(_ => engine)));
        var document = await stages.DocumentAsync("alpha\nbeta\n");

        var (_, before) = await stages.IngestAsync(document);
        engine = new IngestionEngineOptions { Engine = second };
        var (run, after) = await stages.IngestAsync(document, trigger: PrismRag.Ingestion.Contracts.IngestionTriggers.Manual);

        before.Should().Be(JobOutcome.Completed);
        after.Should().Be(JobOutcome.Completed);
        stages.Parser.Parses.Should().Be(1, "the parsed document of the first engine is found");
        stages.Chunker.Runs.Should().Be(1, "the chunks of the first engine are found");
        (await stages.Harness.RunAsync(run)).Status.Should().Be(IngestionRunStatus.Succeeded);
    }
}

using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.AI.Canvas;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Ingestion.Stages;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests.Stages;

/// <summary>The stage runner (C1.4): order, stored results, failures, cancellation, and no workflow engine on the stack.</summary>
[Trait("Category", "Unit")]
public sealed class StageRunnerTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly PlannedStage[] _plan =
    [
        new("begin", PipelineNodeTypes.Begin, default),
        new("parse", PipelineNodeTypes.Parser, default),
        new("chunk", PipelineNodeTypes.TokenChunker, default),
        new("index", PipelineNodeTypes.Indexer, default),
    ];

    [Fact]
    public async Task Stages_run_in_order__each_with_the_hand_off_of_the_one_before()
    {
        var stages = Stages();
        var observer = new Observer();

        var result = await Runner(stages).RunAsync(_plan, default, observer, Cancellation);

        result.End.Should().Be(StageRunEnd.Succeeded);
        observer.Events.Should().Equal("started begin", "completed begin", "started parse", "completed parse", "started chunk", "completed chunk", "started index", "completed index");
        stages.Select(stage => stage.SeenWarnings).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public async Task A_stage_that_finds_its_result_stored__is_reported_as_reused_with_its_key()
    {
        var stages = Stages();
        stages[1].Reused = true;
        var observer = new Observer();

        await Runner(stages).RunAsync(_plan, default, observer, Cancellation);

        observer.Outcomes["parse"].Should().BeEquivalentTo(new { Reused = true, Key = "key-parse" }, options => options.ExcludingMissingMembers());
        observer.Outcomes["chunk"].Reused.Should().BeFalse();
    }

    [Fact]
    public async Task A_failure_that_may_pass__is_tried_again_in_place__then_ends_the_run_as_transient()
    {
        var stages = Stages();
        stages[1].Failures.Enqueue(new TransientPortException("busy"));
        var retried = await Runner(stages, retries: 1).RunAsync(_plan, default, new Observer(), Cancellation);

        var again = Stages();
        again[1].Failures.Enqueue(new TransientPortException("busy"));
        again[1].Failures.Enqueue(new TransientPortException("still busy"));
        var observer = new Observer();
        var redelivered = await Runner(again, retries: 1).RunAsync(_plan, default, observer, Cancellation);

        retried.End.Should().Be(StageRunEnd.Succeeded);
        stages[1].Runs.Should().Be(2);
        redelivered.Should().Be(new StageRunResult(StageRunEnd.Transient, "parse", "still busy"));
        observer.Events.Should().EndWith("failed parse: still busy");
        again[2].Runs.Should().Be(0);
    }

    [Fact]
    public void A_database_that_may_answer_later__counts_as_a_failure_that_may_pass()
    {
        StageRunner.MayPass(new InvalidOperationException("wrapped", new TransientPortException("busy"))).Should().BeTrue();
        StageRunner.MayPass(new PermanentPortException("damaged")).Should().BeFalse();
    }

    [Fact]
    public async Task A_permanent_failure__ends_the_run_with_its_stage__and_no_later_stage_runs()
    {
        var stages = Stages();
        stages[2].Failures.Enqueue(new PermanentPortException("The file is damaged."));
        var observer = new Observer();

        var result = await Runner(stages, retries: 3).RunAsync(_plan, default, observer, Cancellation);

        result.Should().Be(new StageRunResult(StageRunEnd.Failed, "chunk", "The file is damaged."));
        stages[2].Runs.Should().Be(1, "a failure that will not pass is not tried again");
        stages[3].Runs.Should().Be(0);
    }

    [Fact]
    public async Task A_cancel__abandons_the_run_in_its_stage()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var stages = Stages();
        stages[1].OnRun = () => cancel.Cancel();

        var result = await Runner(stages).RunAsync(_plan, default, new Observer(), cancel.Token);

        result.Should().Be(new StageRunResult(StageRunEnd.Cancelled, "parse"));
        stages[2].Runs.Should().Be(0);
    }

    [Fact]
    public async Task A_node_type_without_a_stage__fails_the_run()
    {
        var result = await Runner([]).RunAsync([new PlannedStage("x", "mystery", default)], default, new Observer(), Cancellation);

        result.End.Should().Be(StageRunEnd.Failed);
        result.Message.Should().Contain("mystery");
    }

    [Fact]
    public async Task No_type_of_the_workflow_engine_is_on_the_stack_while_a_stage_runs()
    {
        var stages = Stages();
        StackTrace? seen = null;
        stages[1].OnRun = () => seen = new StackTrace();

        await Runner(stages).RunAsync(_plan, default, new Observer(), Cancellation);

        seen.Should().NotBeNull();
        seen!.GetFrames().Select(frame => frame.GetMethod()?.DeclaringType?.Assembly.GetName().Name)
            .Should().NotContain(name => name == "PrismRag.AI" || (name != null && name.StartsWith("Microsoft.Agents.AI", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_stages_of_a_pipeline__follow_its_edges_from_Begin()
    {
        var canvas = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"pipeline",
             "nodes":[{"id":"i","type":"indexer"},{"id":"c","type":"chunker.token"},{"id":"b","type":"begin"},{"id":"p","type":"parser"}],
             "edges":[{"from":"p","to":"c"},{"from":"b","to":"p"},{"from":"c","to":"i"}]}
            """);

        StageOrder.Of(canvas)!.Select(stage => stage.Stage).Should().Equal("begin", "parse", "chunk", "index");
    }

    [Fact]
    public void A_pipeline_that_branches_or_leaves_a_node_out__is_no_line_of_stages()
    {
        var branching = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"pipeline",
             "nodes":[{"id":"b","type":"begin"},{"id":"p","type":"parser"},{"id":"q","type":"parser"}],
             "edges":[{"from":"b","to":"p"},{"from":"b","to":"q"}]}
            """);
        var unreached = CanvasSerializer.Deserialize("""
            {"schemaVersion":"1.0","kind":"pipeline",
             "nodes":[{"id":"b","type":"begin"},{"id":"p","type":"parser"},{"id":"q","type":"parser"}],
             "edges":[{"from":"b","to":"p"}]}
            """);

        StageOrder.Of(branching).Should().BeNull();
        StageOrder.Of(unreached).Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Every_built_in_pipeline__is_a_line_of_stages_the_module_has(string name)
    {
        var plan = StageOrder.Of(BuiltInPipelines.Get(name));

        plan.Should().NotBeNull();
        plan![0].Stage.Should().Be(IngestionStages.Begin);
        plan[^1].Stage.Should().Be(IngestionStages.Index);
        new IngestionStageRegistry(ModuleStages()).Covers(plan).Should().BeTrue();
    }

    public static TheoryData<string> BuiltIn() => [.. BuiltInPipelines.Names];

    [Fact]
    public void The_engine_is_the_stage_runner_unless_the_setting_says_workflow()
    {
        IngestionEngineOptions.From(Configuration(null)).Engine.Should().Be(IngestionEngineOptions.Stages);
        IngestionEngineOptions.From(Configuration("workflow")).Engine.Should().Be(IngestionEngineOptions.Workflow);
        var wrong = () => IngestionEngineOptions.From(Configuration("graph"));
        wrong.Should().Throw<InvalidOperationException>().WithMessage("*graph*");
    }

    [Fact]
    public void A_skipped_stage__counts_toward_progress__and_keeps_its_key()
    {
        var run = IngestionRun.Queue(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 1, DateTimeOffset.UnixEpoch);
        run.StageStarted("parse", DateTimeOffset.UnixEpoch);
        run.StageCompleted("parse", 3, 4, DateTimeOffset.UnixEpoch, "abc", skipped: true);

        run.Stages.Single().Should().BeEquivalentTo(new { Status = StageRunStatus.Skipped, StageKey = "abc", DurationMs = 3L }, options => options.ExcludingMissingMembers());
        run.Progress.Should().Be(25);
    }

    private static IConfiguration Configuration(string? engine) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [IngestionEngineOptions.Key] = engine }).Build();

    private static IEnumerable<IIngestionStage> ModuleStages() =>
    [
        new BeginNodeFactory.BeginStage(), new ParserNodeFactory.ParseStage(), new ChunkerNodeFactory.ChunkStage(PipelineNodeTypes.TokenChunker, "token"),
        new ChunkerNodeFactory.ChunkStage(PipelineNodeTypes.TitleChunker, "title"), new TransformerNodeFactory.EnrichStage(), new CompilerNodeFactory.CompileStage(), new IndexerNodeFactory.IndexStage(),
    ];

    private static List<ScriptedStage> Stages() => [.. _plan.Select(stage => new ScriptedStage(stage.NodeType, stage.Stage))];

    private static StageRunner Runner(IEnumerable<IIngestionStage> stages, int retries = 0) =>
        new(new IngestionStageRegistry(stages), new EmptyServices(), TimeProvider.System, new StageRunnerOptions { Retries = retries, RetryDelay = TimeSpan.Zero });

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class ScriptedStage(string nodeType, string name) : IIngestionStage
    {
        public string NodeType => nodeType;

        public Queue<Exception> Failures { get; } = new();

        public bool Reused { get; set; }

        public int Runs { get; private set; }

        public int SeenWarnings { get; private set; } = -1;

        public Action? OnRun { get; set; }

        public ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken)
        {
            Runs++;
            OnRun?.Invoke();
            cancellationToken.ThrowIfCancellationRequested();
            if (Failures.TryDequeue(out var failure))
            {
                throw failure;
            }

            var handoff = execution.Handoff ?? new StageHandoff
            {
                Document = DocumentId.New(),
                Generation = 1,
                ConfigHash = "h",
                Source = "s",
                FileName = "f.txt",
                MediaType = "text/plain",
                SizeBytes = 0,
                ContentHash = "c",
            };
            SeenWarnings = execution.Handoff?.Warnings.Count ?? 0;
            return ValueTask.FromResult(new StageOutcome(handoff with { Warnings = [.. handoff.Warnings, new StageWarning(name, name)] }) { Reused = Reused, Key = "key-" + name });
        }
    }

    private sealed class Observer : IStageObserver
    {
        public List<string> Events { get; } = [];

        public Dictionary<string, StageOutcome> Outcomes { get; } = [];

        public ValueTask StartedAsync(PlannedStage stage, CancellationToken cancellationToken)
        {
            Events.Add($"started {stage.Stage}");
            return ValueTask.CompletedTask;
        }

        public ValueTask CompletedAsync(PlannedStage stage, StageOutcome outcome, long durationMs, CancellationToken cancellationToken)
        {
            Events.Add($"completed {stage.Stage}");
            Outcomes[stage.Stage] = outcome;
            return ValueTask.CompletedTask;
        }

        public ValueTask FailedAsync(PlannedStage stage, string message, long durationMs, CancellationToken cancellationToken)
        {
            Events.Add($"failed {stage.Stage}: {message}");
            return ValueTask.CompletedTask;
        }
    }
}

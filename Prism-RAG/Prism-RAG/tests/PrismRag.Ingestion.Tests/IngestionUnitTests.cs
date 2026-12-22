using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Runs;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

internal static class Modes
{
    public static ParsingMode General(int chunkSize = 512) =>
        new("general", null, new ParserSettings(), new ChunkerSettings(chunkSize, 10, ["\n"]), new IndexerSettings(0.1, ["title"]));
}

[Trait("Category", "Unit")]
public sealed class IngestionRunTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private static IngestionRun Queued() => IngestionRun.Queue(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 2, _now);

    [Theory]
    [InlineData("Queued", "Running", true)]
    [InlineData("Queued", "Cancelled", true)]
    [InlineData("Queued", "Succeeded", false)]
    [InlineData("Running", "Succeeded", true)]
    [InlineData("Running", "Queued", true)]
    [InlineData("Failed", "Queued", true)]
    [InlineData("Failed", "Running", false)]
    [InlineData("Succeeded", "Queued", false)]
    [InlineData("Cancelled", "Queued", true)]
    public void Transitions__are_legal_only_as_designed(string from, string to, bool legal) =>
        IngestionTransitions.IsLegal(Enum.Parse<IngestionRunStatus>(from), Enum.Parse<IngestionRunStatus>(to)).Should().Be(legal);

    [Fact]
    public void An_illegal_transition__is_refused_and_changes_nothing()
    {
        var run = Queued();

        var result = run.Succeed(_now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ingestion.illegal_transition");
        run.Status.Should().Be(IngestionRunStatus.Queued);
        run.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void Stages__progress_in_order__and_the_progress_never_goes_back()
    {
        var run = Queued();
        run.Begin(RunId.New(), "builtin:general", "hash", _now).IsSuccess.Should().BeTrue();

        run.StageStarted("parse", _now);
        run.StageStarted("parse", _now);
        run.StageCompleted("parse", 120, 4, _now.AddSeconds(1));
        var afterParse = run.Progress;
        run.StageCompleted("chunk", 30, 4, _now.AddSeconds(2));
        run.StageCompleted("chunk", 30, 4, _now.AddSeconds(3));
        run.StageCompleted("index", 10, 40, _now.AddSeconds(4));
        run.Succeed(_now.AddSeconds(5)).IsSuccess.Should().BeTrue();

        afterParse.Should().Be(25);
        run.Stages.Select(stage => (stage.Stage, stage.Status)).Should().Equal(("parse", StageRunStatus.Succeeded), ("chunk", StageRunStatus.Succeeded), ("index", StageRunStatus.Succeeded));
        run.Stages[0].DurationMs.Should().Be(120);
        run.Progress.Should().Be(100);
        run.FinishedAt.Should().Be(_now.AddSeconds(5));
        run.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<IngestionRunEnded>().Which.Status.Should().Be(IngestionRunStatus.Succeeded);
    }

    [Fact]
    public void A_retry__counts_an_attempt__and_returns_to_the_queue_at_the_stage_that_failed()
    {
        var run = Queued();
        run.Begin(RunId.New(), "builtin:general", "hash", _now);
        run.StageCompleted("parse", 1, 4, _now);
        run.StageStarted("chunk", _now);
        run.StageFailed("chunk", "The chunker gave up.", 5, _now);
        run.Fail("The chunker gave up.", _now);

        run.Requeue().IsSuccess.Should().BeTrue();
        var queued = (run.Status, run.Stage, run.FinishedAt);
        run.Begin(RunId.New(), "builtin:general", "hash", _now.AddMinutes(1));

        queued.Should().Be((IngestionRunStatus.Queued, "chunk", (DateTimeOffset?)null));
        run.Attempt.Should().Be(2);
        run.Error.Should().BeNull();
        run.Stages[^1].Error.Should().Be("The chunker gave up.");
    }

    [Fact]
    public void A_cancel__ends_a_queued_run_at_once__flags_a_running_one__and_is_refused_for_an_ended_one()
    {
        var queued = Queued();
        var running = Queued();
        running.Begin(RunId.New(), "r", "h", _now);

        queued.RequestCancel(_now).IsSuccess.Should().BeTrue();
        running.RequestCancel(_now).IsSuccess.Should().BeTrue();

        queued.Status.Should().Be(IngestionRunStatus.Cancelled);
        running.Status.Should().Be(IngestionRunStatus.Running);
        running.CancelRequested.Should().BeTrue();
        queued.RequestCancel(_now).IsFailure.Should().BeTrue();
        running.Touch(7);
        running.Touch(3);
        running.Version.Should().Be(7);
    }

    [Theory]
    [InlineData("begin", "begin")]
    [InlineData("parser", "parse")]
    [InlineData("chunker.token", "chunk")]
    [InlineData("chunker.title", "chunk")]
    [InlineData("transformer", "enrich")]
    [InlineData("compiler", "compile")]
    [InlineData("indexer", "index")]
    [InlineData("custom", "custom")]
    public void A_node_type__names_its_stage(string type, string stage) => IngestionStages.Of(type).Should().Be(stage);

    [Fact]
    public void State_names__are_read_back()
    {
        foreach (var status in Enum.GetValues<IngestionRunStatus>())
        {
            IngestionTransitions.TryParse(IngestionTransitions.Name(status), out var read).Should().BeTrue();
            read.Should().Be(status);
        }

        IngestionTransitions.TryParse("sideways", out _).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class EffectiveConfigurationTests
{
    [Fact]
    public void A_document_override__takes_precedence_over_the_dataset()
    {
        var dataset = Modes.General();
        var chunker = new ChunkerSettings(128, 0, ["."]);

        var effective = EffectiveConfiguration.From(dataset, new DocumentOverrides(Template: "one", Chunker: chunker));
        var plain = EffectiveConfiguration.From(dataset);

        effective.Mode.Template.Should().Be("one");
        effective.Mode.Chunker.Should().Be(chunker);
        effective.Mode.Parser.Should().Be(dataset.Parser);
        effective.Mode.Indexer.Should().Be(dataset.Indexer);
        plain.Mode.Should().Be(dataset);
    }

    [Fact]
    public void The_hash__is_the_same_whatever_the_order_of_the_properties()
    {
        var one = JsonNode.Parse("""{"b":{"y":2,"x":1},"a":[1,{"q":true,"p":null}]}""");
        var other = JsonNode.Parse("""{"a":[1,{"p":null,"q":true}],"b":{"x":1,"y":2}}""");

        EffectiveConfiguration.HashJson(one).Should().Be(EffectiveConfiguration.HashJson(other)).And.HaveLength(64);
        EffectiveConfiguration.HashJson(JsonNode.Parse("[2,1]")).Should().NotBe(EffectiveConfiguration.HashJson(JsonNode.Parse("[1,2]")), "the order of an array is part of its value");
        EffectiveConfiguration.From(Modes.General()).ConfigHash.Should().Be(EffectiveConfiguration.From(Modes.General()).ConfigHash);
    }

    [Fact]
    public void The_hash__changes_with_any_effective_value()
    {
        var baseline = EffectiveConfiguration.Hash(Modes.General());
        var changed = new[]
        {
            Modes.General(513),
            Modes.General() with { Template = "one" },
            Modes.General() with { Parser = new ParserSettings("1-3") },
            Modes.General() with { Indexer = new IndexerSettings(0.2, ["title"]) },
            Modes.General() with { Chunker = new ChunkerSettings(512, 11, ["\n"]) },
            Modes.General() with { PipelineVersionId = Guid.Empty },
        };

        changed.Select(EffectiveConfiguration.Hash).Should().OnlyHaveUniqueItems().And.NotContain(baseline);
    }
}

[Trait("Category", "Unit")]
public sealed class IngestionEventProjectorTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private static RunEvent Node(string type, string executor, object data, int second) =>
        new(RunId.New(), second, _now.AddSeconds(second), type, executor.Split(':')[1], JsonSerializer.SerializeToElement(data));

    private static IngestionRun Running()
    {
        var run = IngestionRun.Queue(Guid.CreateVersion7(), WorkspaceId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 1, _now);
        run.Begin(RunId.New(), "builtin:general", "hash", _now);
        return run;
    }

    [Fact]
    public void Node_events__become_stage_rows_with_their_timings__and_the_progress_climbs()
    {
        var run = Running();
        var events = new[]
        {
            Node(RunEventTypes.NodeStarted, "begin:begin", new { executorId = "begin:begin", step = 1 }, 1),
            Node(RunEventTypes.NodeCompleted, "begin:begin", new { executorId = "begin:begin", durationMs = 5 }, 2),
            Node(RunEventTypes.NodeStarted, "parser:parse", new { executorId = "parser:parse", step = 2 }, 3),
            Node(RunEventTypes.NodeCompleted, "parser:parse", new { executorId = "parser:parse", durationMs = 900 }, 4),
            Node(RunEventTypes.NodeStarted, "chunker.token:chunk", new { executorId = "chunker.token:chunk", step = 3 }, 5),
        };
        var progress = new List<int>();

        foreach (var runEvent in events)
        {
            IngestionEventProjector.Apply(run, runEvent, 4, log: null).Should().BeTrue();
            progress.Add(run.Progress);
        }

        IngestionEventProjector.Apply(run, Node(RunEventTypes.RunStarted, "x:y", new { }, 6), 4, null).Should().BeFalse();
        IngestionEventProjector.Apply(run, Node(RunEventTypes.NodeStarted, "x:y", new { step = 1 }, 7), 4, null).Should().BeFalse("an event without an executor names no stage");

        run.Stages.Select(stage => (stage.Stage, stage.Status, stage.DurationMs)).Should().Equal(("begin", StageRunStatus.Succeeded, 5L), ("parse", StageRunStatus.Succeeded, 900L), ("chunk", StageRunStatus.Running, (long?)null));
        run.Stages[1].StartedAt.Should().Be(_now.AddSeconds(3));
        run.Stages[1].FinishedAt.Should().Be(_now.AddSeconds(4));
        run.Stage.Should().Be("chunk");
        progress.Should().BeInAscendingOrder().And.EndWith(50);
    }

    [Fact]
    public void A_failed_node__fails_its_stage_with_its_message__and_no_message_carries_the_documents_content()
    {
        var run = Running();
        var secret = "the confidential text of the document";

        IngestionEventProjector.Apply(run, Node(RunEventTypes.NodeStarted, "parser:parse", new { executorId = "parser:parse", step = 1, text = secret }, 1), 4, null);
        IngestionEventProjector.Apply(run, Node(RunEventTypes.NodeFailed, "parser:parse", new { executorId = "parser:parse", code = "node.failed", message = "The file is damaged.", durationMs = 3, text = secret }, 2), 4, null);
        IngestionEventProjector.Apply(run, Node(RunEventTypes.NodeFailed, "parser:parse", new { executorId = "parser:parse" }, 3), 4, null);

        run.Stages.Should().ContainSingle().Which.Should().BeEquivalentTo(new { Stage = "parse", Status = StageRunStatus.Failed, Error = "The stage failed." }, options => options.ExcludingMissingMembers());
        IngestionEventProjector.StageOf(Node(RunEventTypes.NodeFailed, "indexer:index", new { executorId = "indexer:index" }, 1)).Should().Be("index");
        IngestionEventProjector.StageOf(new RunEvent(RunId.New(), 1, _now, RunEventTypes.NodeFailed, null, JsonSerializer.SerializeToElement("text"))).Should().BeNull();
        JsonSerializer.Serialize(run.Stages).Should().NotContain(secret);
    }

    [Fact]
    public void A_node__is_found_through_the_pipelines_canvas_first__and_an_executor_id_without_a_type__names_no_stage()
    {
        var run = Running();
        var byNode = new Dictionary<string, string>(StringComparer.Ordinal) { ["parse"] = "parse" };

        IngestionEventProjector.Apply(run, new RunEvent(RunId.New(), 1, _now, RunEventTypes.NodeStarted, "parse", JsonSerializer.SerializeToElement(new { })), 4, null, byNode).Should().BeTrue("the canvas names the node's stage");
        IngestionEventProjector.Apply(run, new RunEvent(RunId.New(), 2, _now, RunEventTypes.NodeCompleted, "parse", JsonSerializer.SerializeToElement(new { durationMs = "soon" })), 4, null, byNode).Should().BeTrue();
        IngestionEventProjector.Apply(run, new RunEvent(RunId.New(), 3, _now, RunEventTypes.NodeStarted, "other", JsonSerializer.SerializeToElement(new { executorId = "plain" })), 4, null, byNode).Should().BeFalse("neither the canvas nor the executor id names a stage");

        run.Stages.Should().ContainSingle().Which.DurationMs.Should().Be(0, "a duration that is not a number counts as none");
        IngestionEventProjector.StageOf(new RunEvent(RunId.New(), 1, _now, RunEventTypes.NodeFailed, null, JsonSerializer.SerializeToElement(new { executorId = ":node" }))).Should().BeNull();
        IngestionEventProjector.StageOf(new RunEvent(RunId.New(), 1, _now, RunEventTypes.NodeFailed, null, JsonSerializer.SerializeToElement(new { executorId = 7 }))).Should().BeNull();
        IngestionEventProjector.StagesOf(null).Should().BeEmpty();
    }

    [Theory]
    [InlineData("pipeline:0193")]
    [InlineData("ingestion:not-a-run")]
    public async Task A_definition_that_is_not_an_ingestion_runs__is_not_found(string definition)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var source = new PipelineDefinitionSource(new BuiltInPipelineCatalog(), services.GetRequiredService<IServiceScopeFactory>(), new PipelineTestCanvases(TimeProvider.System));

        (await source.FindAsync(new WorkflowRef(definition, "hash", RunKind.Pipeline), WorkspaceId.New(), TestContext.Current.CancellationToken)).Should().BeNull();
        source.Kind.Should().Be(RunKind.Pipeline);
    }
}

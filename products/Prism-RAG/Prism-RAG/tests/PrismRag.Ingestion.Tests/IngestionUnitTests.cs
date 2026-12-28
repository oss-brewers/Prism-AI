using System.Text.Json.Nodes;
using PrismRag.Ingestion.Domain;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

internal static class Modes
{
    public static IngestionConfiguration General(int chunkSize = 512) =>
        new("general", new ParserSettings(), new ChunkerSettings(chunkSize, 10, ["\n"]), new IndexerSettings(0.1, ["title"]));
}

[Trait("Category", "Unit")]
public sealed class IngestionRunTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 28, 9, 0, 0, TimeSpan.Zero);

    private static IngestionRun Queued() => IngestionRun.Queue(Guid.CreateVersion7(), TenantId.New(), DatasetId.New(), DocumentId.New(), "manual", "builtin:general", "hash", 2, _now);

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
        run.Begin("job-1", "builtin:general", "hash", _now).IsSuccess.Should().BeTrue();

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
        run.Begin("job-1", "builtin:general", "hash", _now);
        run.StageCompleted("parse", 1, 4, _now);
        run.StageStarted("chunk", _now);
        run.StageFailed("chunk", "The chunker gave up.", 5, _now);
        run.Fail("The chunker gave up.", _now);

        run.Requeue().IsSuccess.Should().BeTrue();
        var queued = (run.Status, run.Stage, run.FinishedAt);
        run.Begin("job-1", "builtin:general", "hash", _now.AddMinutes(1));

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
        running.Begin("job-1", "r", "h", _now);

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

    // ConfigHashStabilityTests (C4.1): the hashes stored on every document stay what they were. A changed writer would make
    // every document of every dataset look reconfigured, and re-ingest it. The template engine's canonical form (RFC 8785,
    // nulls removed) differs, so the switch waits for C4.4, which moves the configuration onto templates.
    [Theory]
    [InlineData("general", "12823d4ba0d05e611491519f072151fd5bca5175688f6faa5446c705d6b08a2c")]
    [InlineData("one", "6c4ce470ec9dd26952b792278a3447b6f66e104d89f54607176059630d1fc3ff")]
    [InlineData("delimiters", "0bb7ef57a6c32ad3b832d4910638f12dcd1b8deb53cca50ae3e0ca538973783e")]
    public void The_hash__of_a_stored_configuration__does_not_change(string shape, string expected)
    {
        var mode = shape switch
        {
            "one" => Modes.General() with { Template = "one" },
            "delimiters" => Modes.General() with { Chunker = new ChunkerSettings(512, 11, ["\n", "。", "<br>"]) },
            _ => Modes.General(),
        };

        EffectiveConfiguration.Hash(mode).Should().Be(expected);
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
        };

        changed.Select(EffectiveConfiguration.Hash).Should().OnlyHaveUniqueItems().And.NotContain(baseline);
    }
}

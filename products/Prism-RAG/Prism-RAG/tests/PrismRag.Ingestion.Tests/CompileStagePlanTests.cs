using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Stages;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// The compile stage of an ingestion template (C7.1): a document whose template names a compilation template runs a compile
/// stage last before the index, with the reference as pinned; its configuration hash changes with the reference; a
/// document whose template names none runs no compile stage and keeps the hash it always had.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CompileStagePlanTests
{
    private const string Graph = "builtin/graph@sha256:0f1e";

    [Fact]
    public void A_template_that_names_a_compilation_template__plans_a_compile_stage_before_the_index()
    {
        var plan = BuiltInStagePlan.Of(EffectiveConfiguration.From(Modes.General()) with { Compilation = Graph, Extractions = ["builtin/entities-and-relations@1"] })!;

        plan.Select(stage => stage.NodeId).Should().Equal("begin", "parse", "chunk", "enrich", "extract", "compile", "index");
        CompileStage.Template(plan.Single(stage => stage.NodeId == "compile").Config).Should().Be(Graph);
    }

    [Fact]
    public void The_compilation_template__is_part_of_the_configuration_hash__and_its_absence_keeps_the_old_hash()
    {
        var plain = EffectiveConfiguration.From(Modes.General());
        var compiled = plain with { Compilation = Graph };
        var other = plain with { Compilation = "builtin/wiki@sha256:9a8b" };

        BuiltInStagePlan.Of(plain)!.Should().NotContain(stage => stage.NodeId == "compile");
        plain.ConfigHash.Should().Be(EffectiveConfiguration.Hash(plain.Mode), "a configuration without templates keeps the hash it had");
        compiled.ConfigHash.Should().NotBe(plain.ConfigHash).And.NotBe(other.ConfigHash);
    }
}

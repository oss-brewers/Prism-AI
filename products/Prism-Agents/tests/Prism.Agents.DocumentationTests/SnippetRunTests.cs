using Prism.Agents.DocumentationTests.Snippets.Testing;

namespace Prism.Agents.DocumentationTests;

/// <summary>Runs the snippets of the testing guide (<c>docs/guides/testing-and-evaluation.md</c>) as tests, so that the code a reader copies is
/// known to pass, not only to compile.</summary>
[Trait("Category", "Component")]
public sealed class SnippetRunTests
{
    [Fact]
    public async Task The_scripted_run_of_the_testing_guide_passes() => await TestingExamples.ScriptedRunAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task The_record_and_replay_of_the_testing_guide_passes()
    {
        var folder = Directory.CreateTempSubdirectory("prism-agents-docs-");
        try
        {
            await TestingExamples.RecordAndReplayAsync(Path.Combine(folder.FullName, "support.cassette.json"), TestContext.Current.CancellationToken);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task The_evaluation_of_the_testing_guide_passes_against_its_own_baseline()
    {
        var folder = Directory.CreateTempSubdirectory("prism-agents-docs-");
        try
        {
            (await TestingExamples.EvaluateAsync(folder.FullName, TestContext.Current.CancellationToken)).Should().BeTrue();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

namespace PrismRag.Evaluation.Tests;

/// <summary>
/// FR-EXT-008, NFR-QUAL-008: the MVP suite on the Qdrant store scores within 0.02 of the committed baseline, which the same
/// suite makes on the platform's other store; the nightly run (<c>./build.ps1 test-eval -Project qdrant</c>) holds it.
/// </summary>
[Trait("Category", "Eval")]
public sealed class EvaluationOnQdrantTests
{
    [Fact]
    public async Task The_MVP_suite_on_Qdrant__scores_within_the_tolerance_of_the_baseline()
    {
        var root = Root();
        using var reports = new TemporaryFolder();
        var options = new RunOptions(
            Path.Combine(root, "tests", "eval", "suites", "mvp.json"),
            EvaluationMode.Offline,
            Path.Combine(reports.Path, "recordings"),
            Path.Combine(root, "tests", "eval", "baseline.json"),
            Path.Combine(reports.Path, "reports"),
            UpdateBaseline: false,
            Search: SearchStores.Qdrant);
        using var output = new StringWriter();

        var passed = await EvaluationCommand.RunAsync(options, output, TestContext.Current.CancellationToken);

        passed.Should().BeTrue(output.ToString());
        output.ToString().Should().Contain("The quality gate passed.");
    }

    // The folder of the solution, which holds the suites and the baseline.
    private static string Root()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The solution folder was not found above the test assembly.");
    }
}

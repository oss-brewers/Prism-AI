using PrismRag.Testing.ApiHost;

namespace PrismRag.Client.Tests;

/// <summary>
/// The .NET quick-start sample of <c>docs/samples</c> (FR-API-031, WP-9.4): at most 30 lines, it compiles as the
/// file-based program a reader runs, against this build's client, and uploads a document, waits for its ingestion and
/// streams an assistant's answer from a deployment on a port of this machine.
/// </summary>
[Trait("Category", "E2E")]
public sealed class QuickStartSampleTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<string> Samples { get; } = new("dotnet/quickstart.cs", "typescript/quickstart.ts", "python/quickstart.py");

    [Theory]
    [MemberData(nameof(Samples))]
    public async Task Every_quick_start__holds_at_most_30_lines_and_no_secret(string sample)
    {
        var lines = await File.ReadAllLinesAsync(Path.Combine(SampleDeployment.SolutionRoot.FullName, "docs", "samples", sample), Cancellation);

        lines.Length.Should().BeLessThanOrEqualTo(30);
        lines.Should().Contain(line => line.Contains("PRISM_RAG_API_KEY", StringComparison.Ordinal), "the key comes from the environment");
        lines.Should().NotContain(line => line.Contains("prismrag_", StringComparison.Ordinal) && !line.Contains("prismrag_client", StringComparison.Ordinal), "no key is written in a sample");
    }

    [Fact]
    public async Task The_dotnet_quick_start__compiles_and_runs_against_the_test_host()
    {
        await using var deployment = await SampleDeployment.StartAsync(Cancellation);
        deployment.Script.Knowledge.Chunks = [ScriptedKnowledge.Chunk("c1", "Annual leave is twenty-five days.", "leave.txt")];
        deployment.Script.AnswerStreaming("It says annual leave ", "is twenty-five days.");
        var folder = Directory.CreateTempSubdirectory("prismrag-quickstart-");
        try
        {
            // The sample as a reader runs it, with this build's client in place of the published package.
            var client = Path.Combine(SampleDeployment.SolutionRoot.FullName, "src", "Clients", "PrismRag.Client", "PrismRag.Client.csproj");
            var lines = await File.ReadAllLinesAsync(Path.Combine(SampleDeployment.SolutionRoot.FullName, "docs", "samples", "dotnet", "quickstart.cs"), Cancellation);
            lines[0].Should().StartWith("#:package PrismAI.RAG.Client@");
            lines[0] = $"#:project {client}";
            var program = Path.Combine(folder.FullName, "quickstart.cs");
            await File.WriteAllLinesAsync(program, lines, Cancellation);
            var document = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(document, "Annual leave is twenty-five days.\n\nCarry-over is five days at most.", Cancellation);

            var (exitCode, output, error) = await SampleDeployment.RunAsync(
                "dotnet",
                ["run", "quickstart.cs", "--", deployment.Dataset, deployment.Assistant, document],
                folder.FullName,
                deployment.SampleEnvironment,
                TimeSpan.FromMinutes(5),
                Cancellation);

            exitCode.Should().Be(0, $"{output}{error}");
            output.Should().Contain("leave.txt: succeeded").And.Contain("It says annual leave is twenty-five days.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

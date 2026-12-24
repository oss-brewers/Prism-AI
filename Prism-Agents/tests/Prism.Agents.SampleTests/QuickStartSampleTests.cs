using System.Text.RegularExpressions;

namespace Prism.Agents.SampleTests;

/// <summary>WP-8.9 (DX-3; design 01, section 6): the quick start builds and runs with the scripted model; the code in the documentation's quick
/// start is the sample's code; and its application code stays within the twenty lines DX-3 allows.</summary>
[Trait("Category", "Samples")]
public sealed class QuickStartSampleTests
{
    private static readonly string Document = Path.Combine(Samples.Root, "docs", "getting-started", "quick-start.md");

    [Fact]
    public async Task The_quick_start_builds_and_runs_with_the_scripted_model()
    {
        var output = (await Samples.RunAsync("QuickStart")).Succeeded();

        output.Should().Be("The weather in Pune: Sunny in Pune.\n", "the scripted model called the tool and answered with what it returned, and nothing else was written");
    }

    [Fact]
    public void The_code_in_the_documentations_quick_start_is_the_code_of_the_sample()
    {
        var blocks = MarkedBlocks(File.ReadAllText(Document));

        blocks.Should().ContainKey("samples/QuickStart/Program.cs", "the quick start shows the sample's program");
        foreach (var (path, code) in blocks)
        {
            var file = File.ReadAllText(Path.Combine(Samples.Root, path)).ReplaceLineEndings("\n");
            code.Should().Be(file, $"the block marked with {path} is that file, unchanged");
        }
    }

    [Fact]
    public void A_new_developers_steps_stay_within_the_number_DX_3_allows()
    {
        // DX-3: a working agent with one tool takes no more than 20 lines of application code. The steps a new developer writes are the
        // program's statements and declarations: comments, using directives and blank lines are not steps.
        var steps = File.ReadAllLines(Path.Combine(Samples.Folder("QuickStart"), "Program.cs"))
            .Select(l => l.Trim())
            .Where(l => (l.Length > 0 && !l.StartsWith("//", StringComparison.Ordinal) && !l.StartsWith("using ", StringComparison.Ordinal)) || l.StartsWith("using var ", StringComparison.Ordinal))
            .ToList();

        steps.Count.Should().BeLessThanOrEqualTo(20, string.Join("\n", steps));
        var commands = Regex.Count(File.ReadAllText(Document), @"^dotnet (new|add|run)\b", RegexOptions.Multiline);
        commands.Should().BeLessThanOrEqualTo(7, "the quick start's commands: run the sample, or create a project, add four packages and run it");
    }

    /// <summary>The code blocks of a document marked <c>&lt;!-- sample: path --&gt;</c>, by the path they show.</summary>
    internal static Dictionary<string, string> MarkedBlocks(string markdown)
    {
        var blocks = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(markdown.ReplaceLineEndings("\n"), @"<!-- sample: (?<path>[^ ]+) -->\n```[a-z]*\n(?<code>.*?)\n```\n", RegexOptions.Singleline))
        {
            blocks[match.Groups["path"].Value] = match.Groups["code"].Value + "\n";
        }

        return blocks;
    }
}

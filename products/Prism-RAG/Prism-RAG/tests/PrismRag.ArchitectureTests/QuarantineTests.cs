using System.Globalization;
using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// NFR-MNT-010: a flaky test is quarantined, not left to fail at random. A quarantined .NET test is skipped with a reason
/// that starts with "Quarantined", the day it was quarantined and the defect of the register in
/// <c>implementation/STATUS.md</c> that tracks it (<c>Skip = "Quarantined 2026-12-11 D-R1-12: why"</c>); a quarantined web
/// test is skipped with that line as a comment above it. The release check fails on a test quarantined more than five
/// working days before the release.
/// </summary>
public sealed partial class QuarantineTests
{
    /// <summary>The reasons of the quarantined tests under <paramref name="solution"/>, with their files.</summary>
    public static IReadOnlyList<(string File, string Reason)> Quarantined(string solution)
    {
        var found = new List<(string, string)>();
        foreach (var file in Directory.EnumerateFiles(Path.Combine(solution, "tests"), "*.cs", SearchOption.AllDirectories).Where(Source))
        {
            found.AddRange(Reasons(File.ReadAllText(file), DotNetSkip()).Select(reason => (file, reason)));
        }

        // The TypeScript tests: the client's (the web client left with the re-scope, C3.3).
        var clients = Path.Combine(solution, "src", "Clients");
        foreach (var file in (Directory.Exists(clients) ? Directory.EnumerateFiles(clients, "*.test.ts*", SearchOption.AllDirectories) : []).Where(Source))
        {
            found.AddRange(Reasons(File.ReadAllText(file), WebComment()).Select(reason => (file, reason)));
        }

        return found;
    }

    /// <summary>The quarantine reasons the pattern finds in a source file.</summary>
    public static IReadOnlyList<string> Reasons(string source, Regex pattern) =>
        [.. pattern.Matches(source).Select(match => match.Groups["reason"].Value.Trim())];

    /// <summary>Whether a reason names a real day and a defect, and what is wrong with it if not.</summary>
    public static string? Problem(string reason, string register)
    {
        var match = Marker().Match(reason);
        if (!match.Success)
        {
            return $"'{reason}' is not of the form 'Quarantined yyyy-MM-dd D-Rn-nn: why'";
        }

        if (!DateOnly.TryParseExact(match.Groups["day"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return $"'{reason}' names no real day";
        }

        var defect = match.Groups["defect"].Value;
        return register.Contains($"| {defect} |", StringComparison.Ordinal)
            ? null
            : $"'{reason}' names {defect}, which is not in the defect register of implementation/STATUS.md";
    }

    [Fact]
    public void Every_quarantined_test__names_its_day__and_a_defect_of_the_register()
    {
        // The register is the open items of the context layer's STATUS.md (products/Prism-RAG/design, since 2026-12-26).
        var register = File.ReadAllText(Path.Combine(Product.SolutionRoot, "..", "design", "implementation", "STATUS.md"));

        var problems = Quarantined(Product.SolutionRoot)
            .Select(entry => Problem(entry.Reason, register) is { } problem ? $"{entry.File}: {problem}" : null)
            .OfType<string>()
            .ToList();

        problems.Should().BeEmpty("NFR-MNT-010: a quarantined test names the day and the tracked defect");
    }

    [Fact]
    public void A_reason__is_read_from_a_dotnet_skip__and_from_a_comment_above_a_web_test()
    {
        const string dotnet = """
            [Fact(Skip = "Quarantined 2026-12-11 D-R1-12: times out under load")]
            [Fact(Skip = "Needs a GPU")]
            """;
        const string web = """
            // Quarantined 2026-12-11 D-R1-13: waits on a timer
            it.skip('saves', () => {});
            """;

        Reasons(dotnet, DotNetSkip()).Should().Equal("Quarantined 2026-12-11 D-R1-12: times out under load");
        Reasons(web, WebComment()).Should().Equal("Quarantined 2026-12-11 D-R1-13: waits on a timer");
    }

    [Fact]
    public void A_reason__without_its_day__or_with_a_defect_not_in_the_register__is_a_problem()
    {
        const string register = "| D-R1-12 | high | … |";

        Problem("Quarantined 2026-12-11 D-R1-12: times out", register).Should().BeNull();
        Problem("Quarantined D-R1-12: times out", register).Should().Contain("not of the form");
        Problem("Quarantined 2026-02-30 D-R1-12: times out", register).Should().Contain("no real day");
        Problem("Quarantined 2026-12-11 D-R1-99: times out", register).Should().Contain("not in the defect register");
    }

    private static bool Source(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains("node_modules", StringComparison.Ordinal)
        && !path.EndsWith("QuarantineTests.cs", StringComparison.Ordinal);

    [GeneratedRegex(@"Skip\s*=\s*""(?<reason>Quarantined[^""]*)""")]
    private static partial Regex DotNetSkip();

    [GeneratedRegex(@"//\s*(?<reason>Quarantined[^\r\n]*)")]
    private static partial Regex WebComment();

    [GeneratedRegex(@"^Quarantined (?<day>\d{4}-\d{2}-\d{2}) (?<defect>D-R\d+-\d{2}): \S")]
    private static partial Regex Marker();
}

using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// The release check of WP-4.12: every requirement of release 1.0 (R1, R2 and R3 together, product document 06 section
/// 1) has a row in the traceability matrix, and the row names at least one test that exists, as a .NET test class, a web
/// test suite or a Pester suite; every non-functional requirement's row names such a test or a build target. A
/// requirement without one is not delivered, whatever its work package says.
/// </summary>
public sealed partial class TraceabilityTests
{
    /// <summary>
    /// The P0 requirements that the plan delivers after R1, which the owner decides about (D13 in todo.md): until then
    /// the check knows them, and fails when one is delivered, so that the list only shrinks.
    /// </summary>
    private static readonly HashSet<string> _awaitingDecision = new(StringComparer.Ordinal);

    /// <summary>
    /// The folder that holds the platform's specifications (product/ and implementation/). They moved from the
    /// product folder to its docs/ folder on 2026-12-22, so both places are looked at.
    /// </summary>
    internal static string Repository()
    {
        static bool HoldsSpecifications(string folder) =>
            Directory.Exists(Path.Combine(folder, "product")) && Directory.Exists(Path.Combine(folder, "implementation"));

        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            if (HoldsSpecifications(folder.FullName))
            {
                return folder.FullName;
            }

            var docs = Path.Combine(folder.FullName, "docs");
            if (HoldsSpecifications(docs))
            {
                return docs;
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("The folder with product/ and implementation/ was not found above the test assembly.");
    }

    /// <summary>
    /// The families whose P1 requirements are in R2 and R3 (product document 06, section 1), and the ingestion
    /// requirements R3 takes besides.
    /// </summary>
    private static readonly HashSet<string> _releaseOneP1Families = new(StringComparer.Ordinal)
    {
        "PARSE", "CHUNK", "ENR", "IDX", "CHK", "FILE", "DS", "AGT", "TOOL", "ID", "MOD", "API", "ADM", "EXT",
    };

    private static readonly HashSet<string> _releaseOneIngestion = new(StringComparer.Ordinal) { "FR-ING-030", "FR-ING-031", "FR-ING-032", "FR-ING-033" };

    /// <summary>The requirements of the R2 and R3 families that moved to a later release, with the decision that moved them.</summary>
    private static readonly HashSet<string> _movedOut = new(StringComparer.Ordinal)
    {
        "FR-EXT-010", // Prism Workflow as workflow host: R4 under the rule of WP-6.18 (2026-12-11).
    };

    /// <summary>The non-functional requirements of a later release, or shown by an attestation rather than a test or gate.</summary>
    private static readonly HashSet<string> _nonFunctionalElsewhere = new(StringComparer.Ordinal)
    {
        "NFR-QUAL-009", // R4 (exit criterion E4-2), waiting on decision D16.
    };

    /// <summary>The ids of the P0 functional requirements, which are not withdrawn.</summary>
    public static IReadOnlyList<string> P0Requirements(string specification) =>
        [.. specification.Split('\n')
            .Select(line => RequirementRow().Match(line))
            .Where(match => match.Success && match.Groups["priority"].Value.Contains("P0", StringComparison.Ordinal) && !match.Value.Contains("Withdrawn", StringComparison.OrdinalIgnoreCase))
            .Select(match => match.Groups["id"].Value)];

    /// <summary>
    /// The ids of the functional requirements of release 1.0, which are not withdrawn: every P0 requirement, the P1
    /// requirements of the families of R2 and R3, and FR-ING-030 to 033, less those moved to a later release.
    /// </summary>
    public static IReadOnlyList<string> ReleaseOneRequirements(string specification) =>
        [.. specification.Split('\n')
            .Select(line => RequirementRow().Match(line))
            .Where(match => match.Success && !match.Value.Contains("Withdrawn", StringComparison.OrdinalIgnoreCase))
            .Where(match =>
            {
                var id = match.Groups["id"].Value;
                var priority = match.Groups["priority"].Value;
                return !_movedOut.Contains(id)
                    && (priority.Contains("P0", StringComparison.Ordinal)
                        || (priority.Contains("P1", StringComparison.Ordinal) && (_releaseOneP1Families.Contains(id.Split('-')[1]) || _releaseOneIngestion.Contains(id))));
            })
            .Select(match => match.Groups["id"].Value)];

    /// <summary>The ids of the non-functional requirements, which are not withdrawn.</summary>
    public static IReadOnlyList<string> NonFunctionalRequirements(string specification) =>
        [.. specification.Split('\n')
            .Select(line => NonFunctionalRow().Match(line))
            .Where(match => match.Success && !match.Value.Contains("Withdrawn", StringComparison.OrdinalIgnoreCase))
            .Select(match => match.Groups["id"].Value)];

    /// <summary>
    /// The ids a matrix row covers: <c>FR-CHAT-001…005, 020</c> is FR-CHAT-001 to 005 and FR-CHAT-020; a number alone
    /// takes the prefix of the id before it.
    /// </summary>
    public static IReadOnlyList<string> Expand(string cell)
    {
        var ids = new List<string>();
        var prefix = string.Empty;
        foreach (var part in cell.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var match = IdPart().Match(part);
            if (!match.Success)
            {
                continue;
            }

            if (match.Groups["prefix"].Success)
            {
                prefix = match.Groups["prefix"].Value;
            }

            if (prefix.Length == 0)
            {
                continue;
            }

            var from = int.Parse(match.Groups["from"].Value, System.Globalization.CultureInfo.InvariantCulture);
            var to = match.Groups["to"].Success ? int.Parse(match.Groups["to"].Value, System.Globalization.CultureInfo.InvariantCulture) : from;
            ids.AddRange(Enumerable.Range(from, to - from + 1).Select(number => $"{prefix}{number:000}"));
        }

        return ids;
    }

    /// <summary>The tests each requirement's matrix rows name, by requirement.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> MatrixTests(string matrix)
    {
        var tests = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in matrix.Split('\n').Where(line => line.StartsWith("| FR-", StringComparison.Ordinal) || line.StartsWith("| NFR-", StringComparison.Ordinal)))
        {
            var cells = line.Split('|');
            if (cells.Length < 4)
            {
                continue;
            }

            var named = TestName().Matches(cells[3]).Select(match => match.Groups["name"].Value).ToList();
            named.AddRange(TargetName().Matches(cells[3]).Select(match => match.Groups["name"].Value));
            foreach (var id in Expand(cells[1]))
            {
                if (!tests.TryGetValue(id, out var list))
                {
                    tests[id] = list = [];
                }

                list.AddRange(named);
            }
        }

        return tests.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
    }

    /// <summary>The names of the tests that exist: .NET test classes, web test suites and Pester suites.</summary>
    public static IReadOnlySet<string> ExistingTests(string solution)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(solution, "tests"), "*.cs", SearchOption.AllDirectories).Where(Source))
        {
            names.UnionWith(ClassName().Matches(File.ReadAllText(file)).Select(match => match.Groups["name"].Value));
        }

        foreach (var file in Directory.EnumerateFiles(Path.Combine(solution, "src", "Web"), "*.test.ts*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(solution, "src", "Clients"), "*.test.ts", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(solution, "tests"), "*.Tests.ps1", SearchOption.AllDirectories))
            .Where(Source))
        {
            names.UnionWith(SuiteName().Matches(File.ReadAllText(file)).Select(match => match.Groups["name"].Value));
        }

        return names;
    }

    [Fact]
    public void Every_P0_requirement__has_a_matrix_row__naming_a_test_that_exists()
    {
        var repository = Repository();
        var requirements = P0Requirements(File.ReadAllText(Path.Combine(repository, "product", "02-functional-requirements.md")));
        var matrix = MatrixTests(File.ReadAllText(Path.Combine(repository, "implementation", "12-traceability-matrix.md")));
        var existing = ExistingTests(Product.SolutionRoot);

        var missing = requirements.Where(id => !matrix.ContainsKey(id)).ToList();
        var untested = requirements.Where(id => matrix.TryGetValue(id, out var named) && !named.Any(existing.Contains)).ToList();

        requirements.Should().HaveCountGreaterThan(50, "the specification's P0 requirements are found");
        missing.Should().BeEmpty("every P0 requirement has a row in implementation/12-traceability-matrix.md");
        untested.Except(_awaitingDecision).Should().BeEmpty("every P0 requirement's row names a test that exists");
        _awaitingDecision.Except(untested).Should().BeEmpty("a requirement awaiting the owner's decision that now has its test leaves the list");
    }

    [Fact]
    public void Every_requirement_of_release_1_0__has_a_matrix_row__naming_a_test_that_exists()
    {
        var repository = Repository();
        var requirements = ReleaseOneRequirements(File.ReadAllText(Path.Combine(repository, "product", "02-functional-requirements.md")));
        var matrix = MatrixTests(File.ReadAllText(Path.Combine(repository, "implementation", "12-traceability-matrix.md")));
        var existing = ExistingTests(Product.SolutionRoot);

        var missing = requirements.Where(id => !matrix.ContainsKey(id)).ToList();
        var untested = requirements.Where(id => matrix.TryGetValue(id, out var named) && !named.Any(existing.Contains)).ToList();

        requirements.Should().HaveCountGreaterThan(150, "the P0 requirements and the P1 requirements of R2 and R3 are found");
        missing.Should().BeEmpty("every requirement of release 1.0 has a row in implementation/12-traceability-matrix.md");
        untested.Should().BeEmpty("every requirement of release 1.0 has a row naming a test that exists");
    }

    [Fact]
    public void Every_non_functional_requirement__has_a_matrix_row__naming_a_test_or_a_gate_that_exists()
    {
        var repository = Repository();
        var requirements = NonFunctionalRequirements(File.ReadAllText(Path.Combine(repository, "product", "03-non-functional-requirements.md")));
        var matrix = MatrixTests(File.ReadAllText(Path.Combine(repository, "implementation", "12-traceability-matrix.md")));
        var existing = ExistingTests(Product.SolutionRoot);
        var targets = Directory.EnumerateFiles(Path.Combine(Product.SolutionRoot, "build", "targets"), "*.ps1")
            .Select(Path.GetFileNameWithoutExtension)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        var missing = requirements.Where(id => !matrix.ContainsKey(id)).ToList();
        var unshown = requirements
            .Where(id => matrix.TryGetValue(id, out var named) && !named.Any(name => existing.Contains(name) || targets.Contains(name)))
            .ToList();

        requirements.Should().HaveCountGreaterThan(90, "the specification's non-functional requirements are found");
        missing.Should().BeEmpty("every non-functional requirement has a row in implementation/12-traceability-matrix.md");
        unshown.Except(_nonFunctionalElsewhere).Should().BeEmpty("every non-functional requirement's row names a test or a build target that exists");
        _nonFunctionalElsewhere.Except(unshown).Should().BeEmpty("a requirement shown elsewhere that now has its test leaves the list");
    }

    [Fact]
    public void The_requirements_of_release_1_0__are_P0__and_P1_of_the_R2_and_R3_families()
    {
        const string specification = """
            | FR-A-001 | One. | P0 | Yes. |
            | FR-CHUNK-002 | Two. | P1 | Yes. |
            | FR-MEM-003 | Three. | P1 | Yes. |
            | FR-ING-030 | Four. | P1 | Yes. |
            | FR-ING-034 | Five. | P1 | Yes. |
            | FR-EXT-010 | Six. | P1 | Yes. |
            | FR-AGT-007 | Seven. | P2 | Yes. |
            | FR-DS-008 | *Withdrawn.* | P1 | — |
            """;

        ReleaseOneRequirements(specification).Should().Equal("FR-A-001", "FR-CHUNK-002", "FR-ING-030");
    }

    [Fact]
    public void A_matrix_cell__expands_ranges_and_bare_numbers()
    {
        Expand("FR-CHAT-001…003, 020").Should().Equal("FR-CHAT-001", "FR-CHAT-002", "FR-CHAT-003", "FR-CHAT-020");
        Expand(" FR-ID-041 ").Should().Equal("FR-ID-041");
        Expand("FR-DS-001, 002, FR-API-010").Should().Equal("FR-DS-001", "FR-DS-002", "FR-API-010");
        Expand("NFR-QUAL-001…002, 008").Should().Equal("NFR-QUAL-001", "NFR-QUAL-002", "NFR-QUAL-008");
        Expand("see below").Should().BeEmpty();
    }

    [Fact]
    public void The_P0_requirements__are_read_from_the_priority_column__without_the_withdrawn()
    {
        const string specification = """
            | FR-A-001 | One. | P0 | Yes. |
            | FR-A-002 | Two. | P1 | Yes. |
            | FR-A-003 | Three. | P0 (Naive) · P2 (Agentic) | Yes. |
            | FR-A-004 | *Withdrawn.* | P0 | — |
            """;

        P0Requirements(specification).Should().Equal("FR-A-001", "FR-A-003");
    }

    private static bool Source(string path) =>
        !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains("node_modules", StringComparison.Ordinal);

    [GeneratedRegex(@"^\|\s*(?<id>FR-[A-Z]+-\d{3})\s*\|[^|]*\|\s*(?<priority>[^|]*)\|")]
    private static partial Regex RequirementRow();

    [GeneratedRegex(@"^(?<prefix>N?FR-[A-Z]+-)?(?<from>\d{3})(?:…(?<to>\d{3}))?$")]
    private static partial Regex IdPart();

    [GeneratedRegex(@"`(?<name>[A-Za-z][A-Za-z0-9]*)`")]
    private static partial Regex TestName();

    [GeneratedRegex(@"`(?<name>[a-z][a-z0-9]*(?:-[a-z0-9]+)+)`")]
    private static partial Regex TargetName();

    [GeneratedRegex(@"^\|\s*(?<id>NFR-[A-Z]+-\d{3})\s*\|")]
    private static partial Regex NonFunctionalRow();

    [GeneratedRegex(@"\b(?:class|record)\s+(?<name>[A-Za-z][A-Za-z0-9]*)")]
    private static partial Regex ClassName();

    [GeneratedRegex(@"(?:describe|Describe)\s*\(?\s*['""](?<name>[A-Za-z][A-Za-z0-9]*)['""]")]
    private static partial Regex SuiteName();
}

using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>
/// The evidence pack (WP-10.7; product E5-3) builds from the release commit with every link intact: each control of the
/// mapping cites valid identifiers of its frameworks and requirements of the product, every test it links exists in the
/// compiled test assemblies as a test, every document it links exists, and the builder (<c>./build.ps1 evidence-pack</c>)
/// collects every file the pack's tests write. That the linked tests pass is the builder's to show: it runs them on the
/// release commit and fails on any that does not. In the builder's run this test writes the resolved links, which tell
/// the builder which classes of which projects to run.
/// </summary>
public sealed partial class EvidencePackBuildTests
{
    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    private static string MappingPath => Path.Combine(PackFiles.Solution, "docs", "compliance", "controls-mapping.md");

    private static IReadOnlyList<ProductControl> Controls => ControlsMapping.Parse(File.ReadAllText(MappingPath));

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_control__cites_valid_framework_identifiers__product_requirements__and_evidence()
    {
        var controls = Controls;
        var requirements = ProductRequirements();

        controls.Should().HaveCountGreaterThanOrEqualTo(30, "the mapping's rows are read");
        controls.Select(control => control.Id).Should().OnlyHaveUniqueItems().And.Equal(controls.Select((_, index) => $"PC-{index + 1:00}"), "the ids run in order");
        controls.Should().OnlyContain(control => control.Iso.Count > 0 && control.Soc2.Count > 0, "every control is placed in ISO/IEC 27001:2022 and the SOC 2 criteria");
        controls.Should().OnlyContain(control => control.Tests.Count + control.Procedures.Count > 0, "every control has evidence");
        controls.SelectMany(control => control.Iso.Select(ControlsMapping.CheckIso).Concat(control.Soc2.Select(ControlsMapping.CheckSoc2)).Concat(control.Gdpr.Select(ControlsMapping.CheckGdpr)))
            .OfType<string>().Should().BeEmpty("only identifiers the frameworks have are cited");
        controls.SelectMany(control => control.Requirements.Where(id => !requirements.Contains(id)).Select(id => $"{control.Id}: {id}"))
            .Should().BeEmpty("each requirement named is one of the product's");
        controls.SelectMany(control => control.Requirements).Should().Contain(["NFR-SEC-016", "NFR-SEC-017", "NFR-PRIV-001", "NFR-PRIV-002", "NFR-PRIV-003", "NFR-PRIV-004", "NFR-PRIV-005", "NFR-PRIV-006"], "the pack covers the privacy requirements and the audit trail");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_linked_test__exists_in_the_compiled_test_assemblies()
    {
        var (configuration, framework) = TestCatalogue.OwnBuild();
        var projects = Directory.EnumerateDirectories(Path.Combine(PackFiles.Solution, "tests"), "PrismRag.*").Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList();
        var compiled = projects.ToDictionary(project => project, project => TestCatalogue.Load(PackFiles.Solution, project, configuration, framework), StringComparer.Ordinal);
        var unbuilt = compiled.Where(pair => pair.Value is null && pair.Key.EndsWith("Tests", StringComparison.Ordinal)).Select(pair => pair.Key).ToList();
        var classes = compiled.Values.OfType<IReadOnlyList<CompiledTestClass>>().SelectMany(list => list).ToList();
        var problems = new List<string>();
        var resolved = new List<object>();
        foreach (var control in Controls)
        {
            foreach (var link in control.Tests)
            {
                var candidates = classes.Where(candidate => candidate.Name == link.Class && (link.Project is null || candidate.Project == link.Project)).ToList();
                if (candidates.Count != 1)
                {
                    problems.Add(candidates.Count == 0
                        ? $"{control.Id}: no compiled test class {link}{(unbuilt.Count > 0 ? $" (not built: {string.Join(", ", unbuilt)})" : string.Empty)}"
                        : $"{control.Id}: {link} is a class of {string.Join(" and ", candidates.Select(candidate => candidate.Project))}; name the project");
                    continue;
                }

                var found = candidates[0];
                if (link.Method is { } method && !found.Methods.Contains(method))
                {
                    problems.Add($"{control.Id}: {link}: {found.FullName} has no test {method}");
                    continue;
                }

                resolved.Add(new { control = control.Id, project = found.Project, @class = found.FullName, method = link.Method, categories = found.Categories, tests = link.Method is null ? found.Methods.Count : 1 });
            }
        }

        PackFiles.Write("controls/linked-tests.json", JsonSerializer.Serialize(resolved, _indented));

        classes.Should().HaveCountGreaterThan(500, "the compiled test assemblies are read; build the solution first");
        problems.Should().BeEmpty("every test the controls mapping links exists in a compiled test assembly");
        resolved.Should().HaveCountGreaterThanOrEqualTo(80);
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void Every_linked_document__exists()
    {
        var folder = Path.GetDirectoryName(MappingPath)!;
        var missing = Controls.SelectMany(control => control.Documents.Where(link => !File.Exists(Path.Combine(folder, link)) && !Directory.Exists(Path.Combine(folder, link))).Select(link => $"{control.Id}: {link}"));

        missing.Should().BeEmpty();
        Controls.Single(control => control.Requirements.Contains("NFR-SEC-017")).Procedures.Should().ContainSingle(procedure => procedure.Contains("not performed", StringComparison.Ordinal),
            "the mapping says that the independent penetration test has not been performed until it has");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void The_builder__collects_every_file_the_packs_tests_write__and_is_a_target_of_the_build()
    {
        var builder = File.ReadAllText(Path.Combine(PackFiles.Solution, "build", "targets", "evidence-pack.ps1"));
        var written = Directory.EnumerateFiles(Path.Combine(PackFiles.Solution, "tests"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(path => EvidenceWrite().Matches(File.ReadAllText(path)).Select(match => match.Groups["path"].Value))
            .ToHashSet(StringComparer.Ordinal);
        var collected = Expected().Match(builder) is { Success: true } list ? Quoted().Matches(list.Groups["list"].Value).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal) : [];

        written.Should().Contain(["audit/audit-sample.jsonl", "retention/deletion-reports.json", "data-flow/data-flow-inventory.md", "data-flow/egress-observed.json", "controls/linked-tests.json"]);
        collected.Should().BeEquivalentTo(written, "the builder's list of expected files ($expectedFiles in build/targets/evidence-pack.ps1) is the files the tests write");
        File.ReadAllText(Path.Combine(PackFiles.Solution, "build.ps1")).Should().Contain("'evidence-pack'", "the pack is a target of the build");
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void The_catalogue__reads_test_classes__their_inherited_tests_and_their_tiers()
    {
        var (configuration, framework) = TestCatalogue.OwnBuild();
        var own = TestCatalogue.Load(PackFiles.Solution, "PrismRag.Deployment.Tests", configuration, framework)!;

        own.Single(type => type.Name == nameof(EvidencePackBuildTests)).Should().BeEquivalentTo(new
        {
            Project = "PrismRag.Deployment.Tests",
            FullName = typeof(EvidencePackBuildTests).FullName,
            Categories = new[] { "Unit" },
        });
        own.Single(type => type.Name == nameof(EvidencePackBuildTests)).Methods.Should().Contain(nameof(The_catalogue__reads_test_classes__their_inherited_tests_and_their_tiers));
        own.Should().NotContain(type => type.Name == nameof(PackFiles), "a class without tests is not a test class");
        TestCatalogue.Load(PackFiles.Solution, "PrismRag.No.Such.Tests", configuration, framework).Should().BeNull();
    }

    [Fact(Skip = "Retired with the platform's documents on 2026-12-26; C7.6 rebuilds the evidence pack against products/Prism-RAG/design (STATUS, section 5)")]
    public void A_mapping_row__is_read_with_its_links__and_wrong_identifiers_are_named()
    {
        const string Row = "| PC-01 | A control | NFR-SEC-001, FR-ID-020 | A.8.3, A.5.15 | CC6.1 | Art. 32(1)(b) | `IsolationSuiteTests`, `PrismRag.Platform.Tests/WebhookTests.Delivers`; [doc](../operate/x.md#part); Procedure: a person checks it |";

        var control = ControlsMapping.Parse(Row).Single();

        control.Should().BeEquivalentTo(new
        {
            Id = "PC-01",
            Requirements = new[] { "NFR-SEC-001", "FR-ID-020" },
            Iso = new[] { "A.8.3", "A.5.15" },
            Soc2 = new[] { "CC6.1" },
            Gdpr = new[] { "Art. 32(1)(b)" },
            Tests = new[] { new TestLink(null, "IsolationSuiteTests", null), new TestLink("PrismRag.Platform.Tests", "WebhookTests", "Delivers") },
            Documents = new[] { "../operate/x.md" },
            Procedures = new[] { "a person checks it" },
        });
        ControlsMapping.CheckIso("A.8.34").Should().BeNull();
        ControlsMapping.CheckIso("A.8.35").Should().NotBeNull();
        ControlsMapping.CheckIso("A.9.1").Should().NotBeNull("Annex A of the 2022 edition has four themes");
        ControlsMapping.CheckSoc2("CC6.8").Should().BeNull();
        ControlsMapping.CheckSoc2("CC6.9").Should().NotBeNull();
        ControlsMapping.CheckSoc2("P4.3").Should().BeNull();
        ControlsMapping.CheckGdpr("Art. 17(1)").Should().BeNull();
        ControlsMapping.CheckGdpr("Article 17").Should().NotBeNull();
    }

    // The ids of the product's requirements: the first cell of a row of a specification table.
    private static HashSet<string> ProductRequirements() =>
        [.. Directory.EnumerateFiles(Path.Combine(PackFiles.Repository, "product"), "*.md")
            .SelectMany(path => RequirementRow().Matches(File.ReadAllText(path)).Select(match => match.Groups[1].Value))];

    [GeneratedRegex(@"^\|\s*(N?FR-[A-Z]+-\d{3})\s*\|", RegexOptions.Multiline)]
    private static partial Regex RequirementRow();

    [GeneratedRegex(@"(?:EvidenceOutput|PackFiles)\.Write\(\s*""(?<path>[^""]+)""")]
    private static partial Regex EvidenceWrite();

    [GeneratedRegex(@"\$expectedFiles\s*=\s*@\((?<list>[^)]*)\)")]
    private static partial Regex Expected();

    [GeneratedRegex(@"'([^']+)'")]
    private static partial Regex Quoted();
}

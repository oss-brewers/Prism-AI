using System.Text.RegularExpressions;

namespace Prism.Studio.ArchitectureTests;

/// <summary>T12.5, <c>WithoutContextSuite</c> (STU-PLT-4; design 09, section 5.2), a release gate over every tier: the target
/// <c>test-without-context</c> runs the unit, component and runtime tiers with the context plane absent (where <c>WithoutContextTests</c> asserts
/// that no context package is loaded); each tier it leaves out runs without Prism-RAG by default, with a test of its own; and the host carries the
/// context packages only when it is built for them.</summary>
public sealed partial class WithoutContextSuite
{
    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([ProjectGraph.ProductRoot, .. path]));

    [Fact]
    public void The_target_runs_the_unit_component_and_runtime_tiers_with_the_context_plane_absent()
    {
        var script = Read("build.ps1");
        var block = TargetBlock().Match(script);
        block.Success.Should().BeTrue("build.ps1 has the target test-without-context");
        var body = block.Groups[1].Value;
        body.Should().Contain("$env:PRISM_STUDIO_CONTEXT = 'absent'");
        body.Should().Contain("Invoke-UnitTests").And.Contain("Invoke-Tier 'Component'").And.Contain("Invoke-Tier 'Runtime'");
    }

    [Fact]
    public void A_host_without_the_plane_is_asserted_to_load_nothing_of_prism_rag()
    {
        var test = Read("tests", "Prism.Studio.Host.Tests", "PlaneHealthTests.cs");
        test.Should().Contain("public sealed class WithoutContextTests").And.Contain("IsContextAssembly").And.Contain("PRISM_STUDIO_CONTEXT");
    }

    [Fact]
    public void Each_tier_the_target_leaves_out_runs_without_prism_rag_by_default_with_a_test_of_its_own()
    {
        // End to end: a whole solution built and run on a host with no context plane.
        Read("tests", "Prism.Studio.E2E.Tests", "SolutionWithoutContextTests.cs").Should().Contain("[Trait(\"Category\", \"E2E\")]");

        // Security and load: the suites' hosts never enable the context plane; the Standard and Minimal profiles leave it off unless asked.
        foreach (var suite in Directory.EnumerateFiles(Path.Combine(ProjectGraph.ProductRoot, "tests", "Prism.Studio.E2E.Tests", "Suites"), "*.cs"))
        {
            File.ReadAllText(suite).Should().NotContain("Planes:Context:Enabled", $"{Path.GetFileName(suite)} runs without Prism-RAG");
        }

        Read("deploy", "standard", "compose.yaml").Should().Contain("Prism__Studio__Planes__Context__Enabled: ${PRISM_STUDIO_CONTEXT_ENABLED:-false}");
        Read("deploy", "minimal", "compose.yaml").Should().NotContain("Prism__Studio__Planes__Context__Enabled: 'true'", "the context role is the overlay compose.context.yaml");

        // Contract: the context plane's own contract suite is apart (Prism.Studio.Planes.Context.Tests); the three planes' run without it.
        Read("tests", "Prism.Studio.Contract.Tests", "InProcessBinding.cs").Should().NotContain("Context:Enabled");
    }

    [Fact]
    public void The_host_references_the_context_packages_only_when_built_for_a_deployment_with_prism_rag()
    {
        var project = Read("hosts", "Prism.Studio.Host", "Prism.Studio.Host.csproj");
        var conditioned = ConditionedGroup().Match(project);
        conditioned.Success.Should().BeTrue("the context packages are in an item group conditioned on PrismStudioContext");
        conditioned.Groups[1].Value.Should().Contain("Prism.Studio.Planes.Context");
        ConditionedGroup().Replace(project, string.Empty).Should().NotContain("Prism.Studio.Planes.Context").And.NotContain("Prism.Studio.Nodes.Context");
    }

    [GeneratedRegex(@"'test-without-context'\s*\{(.*?)\n    \}", RegexOptions.Singleline)]
    private static partial Regex TargetBlock();

    [GeneratedRegex(@"<ItemGroup Condition=""'\$\(PrismStudioContext\)' == 'true'"">(.*?)</ItemGroup>", RegexOptions.Singleline)]
    private static partial Regex ConditionedGroup();
}

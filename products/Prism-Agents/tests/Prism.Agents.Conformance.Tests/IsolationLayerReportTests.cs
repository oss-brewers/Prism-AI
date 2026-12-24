using System.Text.RegularExpressions;
using Prism.Agents.Conformance.Isolation;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-3.5: the report of the six layers of design 09, section 4 names, for each, tests that exist.</summary>
[Trait("Category", "Unit")]
public sealed class IsolationLayerReportTests
{
    [Fact]
    public void The_report_has_the_six_layers_in_order()
    {
        IsolationLayerReport.Layers.Select(l => l.Number).Should().Equal(1, 2, 3, 4, 5, 6);
        IsolationLayerReport.Layers.Should().OnlyContain(l => l.ProvedBy.Count > 0 && l.Requirements.Length > 0);
    }

    public static TheoryData<int, string> Proofs()
    {
        var data = new TheoryData<int, string>();
        foreach (var layer in IsolationLayerReport.Layers)
        {
            foreach (var proof in layer.ProvedBy)
            {
                data.Add(layer.Number, proof);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Proofs))]
    public void Every_test_the_report_names_exists(int layer, string proof)
    {
        var parts = proof.Split('/');
        parts.Should().HaveCount(2, $"layer {layer} names its proof as project/class");
        var folder = Path.Combine(Root(), "tests", parts[0]);
        Directory.Exists(folder).Should().BeTrue($"layer {layer} names the project {parts[0]}");
        var pattern = new Regex($@"\b(class|record)\s+{Regex.Escape(parts[1])}\b");
        Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Any(f => pattern.IsMatch(File.ReadAllText(f))).Should().BeTrue($"layer {layer} names the test {proof}");
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Prism.Agents.slnx was not found above the test's folder.");
    }
}

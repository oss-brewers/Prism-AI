namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-9.2: the platform descriptor matches what the matrix found. The sandbox cells of <c>docs/conformance/matrix.md</c> are read: a cell
/// that passed ran a runtime the descriptor supports on its platform, a cell whose engine refused the runtime is one the descriptor refuses there,
/// and every level the descriptor gives on Linux has a cell, so that no level is claimed without a row to run it.</summary>
[Trait("Category", "Unit")]
public sealed class SandboxPlatformMatrixTests
{
    private static readonly string[] Platforms = ["linux", "windows", "osx"];

    [Fact]
    public void Every_sandbox_cell_names_a_known_platform_and_a_result()
    {
        var cells = SandboxCells();

        cells.Should().NotBeEmpty("the matrix has a table of sandbox cells");
        foreach (var cell in cells)
        {
            Platforms.Should().Contain(cell.Platform, $"cell {cell.Id} names its platform");
            cell.Result.Should().MatchRegex("^(passed|refused|pipeline only, not yet run|not in the pipeline)", $"cell {cell.Id} says what it found");
            if (cell.Result.StartsWith("passed", StringComparison.Ordinal) || cell.Result.StartsWith("refused", StringComparison.Ordinal))
            {
                cell.Date.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2}$", $"cell {cell.Id} was run, so it has a date");
            }
        }
    }

    [Fact]
    public void A_cell_that_passed_ran_a_runtime_the_descriptor_supports_and_a_refused_one_is_refused_by_it()
    {
        foreach (var cell in SandboxCells())
        {
            var supported = SandboxPlatformDescriptor.For(cell.Platform, cell.RemoteEngine).Supports(cell.Runtime, out var reason);
            if (cell.Result.StartsWith("passed", StringComparison.Ordinal))
            {
                supported.Should().BeTrue($"cell {cell.Id} passed with '{cell.Runtime ?? "default"}' on {cell.Platform}, so the descriptor must offer it ({reason})");
            }
            else if (cell.Result.StartsWith("refused", StringComparison.Ordinal))
            {
                supported.Should().BeFalse($"the engine of cell {cell.Id} refused '{cell.Runtime}' on {cell.Platform}, so the descriptor must refuse it too");
            }
        }
    }

    [Fact]
    public void Every_level_the_descriptor_gives_on_Linux_has_a_cell()
    {
        var levels = SandboxCells().Where(c => c.Platform == "linux" && !c.RemoteEngine).Select(c => ContainerRuntimeSelector.LevelOf(c.Runtime)).ToHashSet();

        levels.Should().BeEquivalentTo(SandboxPlatformDescriptor.For("linux").Levels);
    }

    /// <summary>The rows of the table under the heading "Sandbox cells": <c>| Cell | Provider | Platform | Engine | Runtime | Result | Date |</c>.</summary>
    private static List<SandboxCell> SandboxCells()
    {
        var lines = File.ReadAllLines(Path.Combine(SolutionRoot(), "docs", "conformance", "matrix.md"));
        var start = Array.FindIndex(lines, l => l.StartsWith("## Sandbox cells", StringComparison.Ordinal));
        start.Should().BeGreaterThan(-1, "matrix.md has a section 'Sandbox cells'");
        var rows = lines.Skip(start + 1).SkipWhile(l => !l.StartsWith('|')).TakeWhile(l => l.StartsWith('|')).Skip(2);
        return
        [
            .. rows.Select(row => row.Trim().Trim('|').Split('|').Select(c => c.Trim().Trim('`')).ToArray())
                .Select(c => new SandboxCell(c[0], c[2], c[4] is "default" ? null : c[4], c[3].Contains("remote", StringComparison.OrdinalIgnoreCase), c[5], c[6])),
        ];
    }

    private static string SolutionRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Prism.Agents.slnx was not found above the test's folder.");
    }

    private sealed record SandboxCell(string Id, string Platform, string? Runtime, bool RemoteEngine, string Result, string Date);
}

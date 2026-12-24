using System.Text.RegularExpressions;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-6.4: no component writes a file of a run anywhere but through <c>IFileStore</c> (design 10, section 15; ART-1, ART-4): no source
/// project writes to the host's file system. A file's name is a label and never becomes a path on a host. The sandbox providers of the reference
/// table are exempt: they move files into and out of a sandbox, which is not the host's file system (design 10, section 6). So is the command-line
/// tool, which writes the file an operator names, such as an audit export, and no file of a run (design 11, section 10; WP-3.11), and the testing
/// package, which writes the cassette a test names (design 13, section 4; WP-8.6), and the evaluation package, which writes the report and the
/// baseline its caller names (design 13, section 7; WP-8.7).</summary>
[Trait("Category", "Unit")]
public sealed partial class FileStoreRuleTests
{
    [Fact]
    public void No_source_project_writes_to_the_file_system()
    {
        SolutionModel.SourceProjects.Where(p => !Rules.SandboxProviders.Contains(p, StringComparer.Ordinal) && p is not "Prism.Agents.Cli" and not "Prism.Agents.Testing" and not "Prism.Agents.Evaluation")
            .SelectMany(p => SolutionModel.SourceFiles(p).SelectMany(f => Violations(f, File.ReadAllText(f)))).Should().BeEmpty();
    }

    [Fact]
    public void The_rule_sees_each_way_of_writing_a_file()
    {
        foreach (var code in new[] { "File.WriteAllBytes(path, data);", "File.WriteAllTextAsync(p, t)", "File.Create(p)", "File.OpenWrite(p)", "File.AppendAllText(p, t)",
                     "new FileStream(p, FileMode.Create)", "File.Move(a, b)", "File.Copy(a, b)", "Directory.CreateDirectory(p)" })
        {
            Violations("x.cs", code).Should().ContainSingle(code);
        }

        Violations("x.cs", "await stores.Files.WriteAsync(tenant, file, content, ct); // IFileStore").Should().BeEmpty();
        Violations("x.cs", "File.ReadAllText(path)").Should().BeEmpty("reading is not writing");
    }

    private static IEnumerable<string> Violations(string file, string source) =>
        Writes().Matches(source).Select(m => $"{Path.GetFileName(file)}: {m.Value}");

    [GeneratedRegex(@"\b(File\.(WriteAll\w*|AppendAll\w*|Create\w*|OpenWrite|Move|Copy|Replace)\s*\(|new\s+FileStream\s*\(|Directory\.CreateDirectory\s*\()")]
    private static partial Regex Writes();
}

using System.Xml.Linq;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: the banned symbol file is applied to every source project, and no source project starts a process, loads an assembly or
/// compiles code (design 01, section 3, rule 9; SEC-5, SBX-1).</summary>
[Trait("Category", "Unit")]
public sealed class BannedApiRuleTests
{
    [Fact]
    public void The_banned_symbol_file_is_applied_to_every_source_project()
    {
        var targets = XDocument.Load(Path.Combine(SolutionModel.Root, "Directory.Build.targets"));
        targets.Descendants("AdditionalFiles").Select(e => e.Attribute("Include")!.Value).Should().Contain(v => v.EndsWith("BannedSymbols.txt", StringComparison.Ordinal));
        foreach (var project in SolutionModel.SourceProjects)
        {
            SolutionModel.Resolved(project).Select(p => p.Id).Should().Contain("Microsoft.CodeAnalysis.BannedApiAnalyzers", $"{project} is analysed against BannedSymbols.txt");
        }

        var banned = File.ReadAllLines(Path.Combine(SolutionModel.Root, "BannedSymbols.txt"));
        foreach (var symbol in new[] { "System.Diagnostics.Process.Start", "System.Reflection.Assembly.Load", "CSharpScript", "System.DateTime.UtcNow", "System.Threading.Tasks.Task`1.Result",
                     "System.Threading.Tasks.Task.Wait", "System.Threading.Thread.Sleep", "System.Net.Http.HttpClient.#ctor", "System.Environment.GetEnvironmentVariable" })
        {
            banned.Should().Contain(l => l.Contains(symbol, StringComparison.Ordinal), $"document 00, section 4, bans {symbol}");
        }
    }

    [Fact]
    public void No_source_project_outside_the_sandbox_providers_starts_a_process_or_loads_code()
    {
        // WP-6.1 (design 10, section 1; SBX-1): the only exemption is a sandbox provider of the reference table.
        Rules.SandboxProviders.Should().OnlyContain(p => SolutionModel.Table.ContainsKey(p) && SolutionModel.Table[p].CreatedBy.StartsWith("WP-6.", StringComparison.Ordinal));
        SolutionModel.SourceProjects.Where(p => !Rules.SandboxProviders.Contains(p, StringComparer.Ordinal))
            .SelectMany(p => SolutionModel.SourceFiles(p).SelectMany(f => Rules.NoDynamicCodeOutsideSandboxProviders(p, f, File.ReadAllText(f)))).Should().BeEmpty();
        Rules.NoDynamicCodeOutsideSandboxProviders("Prism.Agents", "z.cs", "Process.Start(\"python\");").Should().ContainSingle("the core may not run code");
        Rules.NoDynamicCodeOutsideSandboxProviders("Prism.Agents.Sandbox.Container", "z.cs", "Process.Start(\"runsc\");").Should().BeEmpty("a provider may");
    }

    [Fact]
    public void No_source_project_starts_a_process_loads_an_assembly_or_compiles_code()
    {
        SolutionModel.SourceProjects.SelectMany(SolutionModel.SourceFiles).SelectMany(f => Rules.NoDynamicCode(f, File.ReadAllText(f))).Should().BeEmpty();
        SolutionModel.Assemblies.SelectMany(a => a.GetReferencedAssemblies()).Select(r => r.Name)
            .Should().NotContain(n => n!.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal), "no source project compiles code at run time");
    }
}

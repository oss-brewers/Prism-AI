using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;

namespace Prism.Studio.ArchitectureTests;

/// <summary>T12.1: the packages <c>./build.ps1 pack</c> made (design 01, section 2). The set equals the committed list <c>build/packages.txt</c>;
/// each identity is <c>PrismAI.Studio.*</c> over assemblies named <c>Prism.Studio.*</c>; no package depends on a module, which only the server's
/// package carries; and every assembly a package holds finds each of Studio's assemblies it references in the same package or in a package it
/// depends on. The target sets <c>PRISM_STUDIO_PACKAGES</c> to its output; without it the test reads <c>artifacts/packages</c>, and is skipped
/// when nothing was packed.</summary>
public sealed class PackageSetTests
{
    private static readonly string[] Modules = ["Apps", "Catalogue", "Channels", "Design", "Identity", "Operate", "Publishing", "Workspaces"];

    [Fact]
    public void The_packed_set_equals_the_committed_list()
    {
        var packages = Packages();
        var expected = Committed();
        packages.Select(p => p.Id).Should().BeEquivalentTo(expected, "build/packages.txt lists every package that is packed, and only those");
    }

    [Fact]
    public void Each_package_is_named_PrismAI_Studio_over_assemblies_named_Prism_Studio()
    {
        foreach (var package in Packages())
        {
            package.Id.Should().StartWith("PrismAI.Studio.");
            package.Assemblies.Should().NotBeEmpty($"{package.Id} holds its assembly");
            package.Assemblies.Keys.Should().OnlyContain(a => a.StartsWith("Prism.Studio.", StringComparison.Ordinal) || a == "prism-studio", package.Id);
            var own = package.Id.Replace("PrismAI.Studio.", "Prism.Studio.", StringComparison.Ordinal);
            if (package.Id != "PrismAI.Studio.Cli")
            {
                package.Assemblies.Keys.Should().Contain(own, $"{package.Id} holds the assembly of its project");
            }
        }
    }

    [Fact]
    public void No_package_depends_on_a_module()
    {
        var modules = Modules.SelectMany(m => new[] { $"PrismAI.Studio.{m}", $"PrismAI.Studio.{m}.Contracts" }).ToHashSet(StringComparer.Ordinal);
        foreach (var package in Packages())
        {
            package.Dependencies.Where(modules.Contains).Should().BeEmpty($"{package.Id} depends on no module: the modules are carried by the server's package");
        }

        Packages().Where(p => p.Id != "PrismAI.Studio.Server" && p.Id != "PrismAI.Studio.Cli")
            .SelectMany(p => p.Assemblies.Keys.Select(a => (p.Id, Assembly: a)))
            .Where(x => Modules.Any(m => x.Assembly == $"Prism.Studio.{m}" || x.Assembly == $"Prism.Studio.{m}.Contracts"))
            .Should().BeEmpty("only the server's package carries modules");
    }

    [Fact]
    public void Every_assembly_finds_what_it_references_of_Studio_in_its_package_or_its_dependencies()
    {
        var packages = Packages().ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var package in packages.Values)
        {
            var reachable = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>([package.Id]);
            while (queue.TryDequeue(out var id))
            {
                if (!seen.Add(id) || !packages.TryGetValue(id, out var found))
                {
                    continue;
                }

                reachable.UnionWith(found.Assemblies.Keys);
                foreach (var dependency in found.Dependencies)
                {
                    queue.Enqueue(dependency);
                }
            }

            foreach (var (assembly, references) in package.Assemblies)
            {
                references.Where(r => r.StartsWith("Prism.Studio.", StringComparison.Ordinal) && !reachable.Contains(r))
                    .Should().BeEmpty($"{assembly} in {package.Id} references only what its package or its dependencies hold");
            }
        }
    }

    private static string[] Committed() =>
        [.. File.ReadAllLines(Path.Combine(ProjectGraph.ProductRoot, "build", "packages.txt"))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];

    private static List<PackedPackage> Packages()
    {
        var folder = Environment.GetEnvironmentVariable("PRISM_STUDIO_PACKAGES") is { Length: > 0 } set ? set : Path.Combine(ProjectGraph.ProductRoot, "artifacts", "packages");
        var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.nupkg").Where(f => !f.EndsWith(".snupkg", StringComparison.Ordinal)).ToList() : [];
        if (files.Count == 0)
        {
            Assert.Skip($"Nothing was packed in {folder}: ./build.ps1 pack packs and runs this test.");
        }

        return [.. files.Select(Read)];
    }

    private static PackedPackage Read(string file)
    {
        using var archive = ZipFile.OpenRead(file);
        var nuspec = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal) && !e.FullName.Contains('/', StringComparison.Ordinal));
        XDocument document;
        using (var stream = nuspec.Open())
        {
            document = XDocument.Load(stream);
        }

        var id = document.Descendants().First(e => e.Name.LocalName == "id").Value;
        var dependencies = document.Descendants().Where(e => e.Name.LocalName == "dependency").Select(e => e.Attribute("id")!.Value).Distinct().ToList();
        var assemblies = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(e => (e.FullName.StartsWith("lib/", StringComparison.Ordinal) || e.FullName.StartsWith("tools/", StringComparison.Ordinal))
                     && e.FullName.EndsWith(".dll", StringComparison.Ordinal)))
        {
            var name = Path.GetFileNameWithoutExtension(entry.Name);
            if (entry.FullName.StartsWith("tools/", StringComparison.Ordinal) && !name.StartsWith("Prism.Studio.", StringComparison.Ordinal) && name != "prism-studio")
            {
                continue; // a tool package carries its third-party dependencies beside it
            }

            using var memory = new MemoryStream();
            using (var stream = entry.Open())
            {
                stream.CopyTo(memory);
            }

            memory.Position = 0;
            using var pe = new PEReader(memory);
            var metadata = pe.GetMetadataReader();
            assemblies[name] = [.. metadata.AssemblyReferences.Select(h => metadata.GetString(metadata.GetAssemblyReference(h).Name))];
        }

        return new PackedPackage(id, dependencies, assemblies);
    }

    private sealed record PackedPackage(string Id, IReadOnlyList<string> Dependencies, IReadOnlyDictionary<string, IReadOnlyList<string>> Assemblies);
}

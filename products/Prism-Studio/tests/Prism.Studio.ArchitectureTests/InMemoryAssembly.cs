using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Prism.Studio.ArchitectureTests;

/// <summary>Compiles a small offending assembly in memory, for the companion test of each assembly rule.</summary>
internal static class InMemoryAssembly
{
    public static Assembly Compile(string source, params Type[] referencing)
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var references = platform.Select(p => MetadataReference.CreateFromFile(p))
            .Concat(referencing.Select(t => MetadataReference.CreateFromFile(t.Assembly.Location)))
            .ToList();
        var compilation = CSharpCompilation.Create(
            "Prism.Studio.Offending." + Guid.NewGuid().ToString("N"),
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        if (!result.Success)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        }

        return Assembly.Load(stream.ToArray());
    }
}

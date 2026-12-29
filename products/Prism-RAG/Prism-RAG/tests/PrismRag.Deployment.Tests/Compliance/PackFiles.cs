using System.Text;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>
/// The folders the evidence pack's tests read (the solution and Prism-RAG's design beside it) and the one they write to in the
/// pack's run: <c>PRISM_RAG_EVIDENCE_DIR</c>, which <c>./build.ps1 evidence-pack</c> sets. Without it nothing is written.
/// </summary>
public static class PackFiles
{
    /// <summary>The variable that names the pack's folder.</summary>
    public const string Variable = "PRISM_RAG_EVIDENCE_DIR";

    /// <summary>The solution folder, which holds <c>PrismRag.slnx</c>.</summary>
    public static string Solution { get; } = Find(folder => File.Exists(Path.Combine(folder, "PrismRag.slnx")), "PrismRag.slnx");

    /// <summary>
    /// The folder of Prism-RAG's specifications, which holds <c>product/</c> and <c>implementation/</c>:
    /// <c>products/Prism-RAG/design</c>, beside the solution. Found when first asked for, so that a test that does not
    /// read it runs wherever the solution is.
    /// </summary>
    public static string Repository => _specifications.Value;

    private static readonly Lazy<string> _specifications = new(Specifications);

    /// <summary>Writes a file of the pack in its run; returns the path, or null when the run is not the pack's.</summary>
    public static string? Write(string relativePath, string content)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } folder)
        {
            return null;
        }

        var path = Path.GetFullPath(Path.Combine(folder, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.ReplaceLineEndings("\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>The folder with product/ and implementation/: design/ above the tests (products/Prism-RAG/design), since 2026-12-26.</summary>
    private static string Specifications()
    {
        static bool Holds(string folder) => Directory.Exists(Path.Combine(folder, "product")) && Directory.Exists(Path.Combine(folder, "implementation"));
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var design = Path.Combine(folder.FullName, "design");
            if (Holds(design))
            {
                return design;
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("The folder design/ with product/ and implementation/ was not found above the tests.");
    }

    private static string Find(Func<string, bool> holds, string what)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !holds(folder.FullName))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException($"The folder with {what} was not found above the tests.");
    }
}

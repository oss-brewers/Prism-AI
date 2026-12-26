using System.Text;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>
/// The folders the evidence pack's tests read (the solution and the repository above it) and the one they write to in the
/// pack's run: <c>PRISM_RAG_EVIDENCE_DIR</c>, which <c>./build.ps1 evidence-pack</c> sets. Without it nothing is written.
/// </summary>
public static class PackFiles
{
    /// <summary>The variable that names the pack's folder.</summary>
    public const string Variable = "PRISM_RAG_EVIDENCE_DIR";

    /// <summary>The solution folder, which holds <c>PrismRag.slnx</c>.</summary>
    public static string Solution { get; } = Find(folder => File.Exists(Path.Combine(folder, "PrismRag.slnx")), "PrismRag.slnx");

    /// <summary>The repository, which holds the specifications above the solution.</summary>
    public static string Repository { get; } = Specifications();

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

    /// <summary>The folder with the platform's product/ and implementation/: beside the solution, or under docs/ since 2026-12-22.</summary>
    private static string Specifications()
    {
        static bool Holds(string folder) => Directory.Exists(Path.Combine(folder, "product")) && Directory.Exists(Path.Combine(folder, "implementation"));
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            if (Holds(folder.FullName))
            {
                return folder.FullName;
            }

            if (Holds(Path.Combine(folder.FullName, "docs")))
            {
                return Path.Combine(folder.FullName, "docs");
            }

            folder = folder.Parent;
        }

        throw new InvalidOperationException("The folder with product/ and implementation/ was not found above the tests.");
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

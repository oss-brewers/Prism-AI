using System.Text;

namespace PrismRag.Testing.Infrastructure;

/// <summary>
/// Where a test that produces compliance evidence (WP-10.7) writes it: the folder named by
/// <c>PRISM_RAG_EVIDENCE_DIR</c>, which the target <c>./build.ps1 evidence-pack</c> sets for the run of the pack's tests.
/// Without the variable nothing is written, so that an ordinary run of the test leaves no file behind.
/// </summary>
public static class EvidenceOutput
{
    /// <summary>The variable that names the folder.</summary>
    public const string Variable = "PRISM_RAG_EVIDENCE_DIR";

    /// <summary>The folder evidence is written to, or null when the run is not the pack's.</summary>
    public static string? Folder => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } folder ? folder : null;

    /// <summary>Writes a file of the pack, at a path relative to its folder, with Unix line ends; does nothing outside the pack's run.</summary>
    /// <param name="relativePath">The path in the pack, such as <c>audit/audit-sample.jsonl</c>.</param>
    /// <param name="content">The file's text.</param>
    /// <returns>The full path written, or null when nothing was.</returns>
    public static string? Write(string relativePath, string content)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        ArgumentNullException.ThrowIfNull(content);
        if (Folder is not { } folder)
        {
            return null;
        }

        var path = Path.GetFullPath(Path.Combine(folder, relativePath));
        if (!path.StartsWith(Path.GetFullPath(folder), StringComparison.Ordinal))
        {
            throw new ArgumentException("An evidence file stays inside the pack's folder.", nameof(relativePath));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.ReplaceLineEndings("\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }
}

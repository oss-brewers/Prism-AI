using System.Text.Json;

namespace Prism.Agents.PrismRag;

/// <summary>The routes and shapes of Prism-RAG's API that the connection depends on, as the recorded contract file
/// <c>Contract/prism-rag-v1.contract.json</c> holds them (design 07, section 6.1; WP-5.5): each operation the package calls, with its request
/// and responses and every schema they reach, as read from Prism-RAG's OpenAPI description, and the version of the API and the commit it was read
/// from. The contract tests check every request the package sends and every response it reads against it.</summary>
public static class PrismRagContract
{
    private static readonly Lazy<JsonElement> Contract = new(Load);

    /// <summary>The recorded contract, as JSON.</summary>
    public static JsonElement Document => Contract.Value;

    /// <summary>The version of Prism-RAG's API the contract was read from, such as <c>1.0.0</c>.</summary>
    public static string ApiVersion => Document.GetProperty("source").GetProperty("apiVersion").GetString()!;

    /// <summary>The commit of the suite's repository the contract was read from.</summary>
    public static string SourceCommit => Document.GetProperty("source").GetProperty("commit").GetString()!;

    /// <summary>The range of Prism-RAG API versions the package supports.</summary>
    public static string SupportedApiVersions => Document.GetProperty("supportedApiVersions").GetString()!;

    /// <summary>The operations the package calls, as <c>METHOD /path</c>.</summary>
    public static IReadOnlyList<string> Operations =>
        [.. Document.GetProperty("paths").EnumerateObject().SelectMany(p => p.Value.EnumerateObject().Select(m => $"{m.Name.ToUpperInvariant()} {p.Name}"))];

    private static JsonElement Load()
    {
        using var stream = typeof(PrismRagContract).Assembly.GetManifestResourceStream("Prism.Agents.PrismRag.prism-rag-v1.contract.json")
            ?? throw new InvalidOperationException("The recorded contract of Prism-RAG's API is not embedded in the package.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}

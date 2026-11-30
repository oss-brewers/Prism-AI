using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Evaluation;

/// <summary>A question whose answer lies in known documents, and, where they can be named, the passages that hold it.</summary>
/// <param name="Id">The case's id.</param>
/// <param name="Question">The question.</param>
/// <param name="Documents">The file names of the documents that answer it.</param>
/// <param name="Passages">The passages that answer it; empty when only the documents are known, as for a table.</param>
public sealed record RetrievalCase(string Id, string Question, IReadOnlyList<string> Documents, IReadOnlyList<string> Passages);

/// <summary>A question with a reference answer and the documents that hold it.</summary>
/// <param name="Id">The case's id.</param>
/// <param name="Question">The question.</param>
/// <param name="Reference">The reference answer.</param>
/// <param name="Documents">The file names of the documents that hold the answer.</param>
public sealed record AnswerCase(string Id, string Question, string Reference, IReadOnlyList<string> Documents);

/// <summary>A question the corpus does not answer, which the assistant should decline.</summary>
/// <param name="Id">The case's id.</param>
/// <param name="Question">The question.</param>
public sealed record UnanswerableCase(string Id, string Question);

/// <summary>How many cases of each set a suite takes, the first ones in their files' order; all of them when null.</summary>
/// <param name="Retrieval">Of <c>retrieval.jsonl</c>.</param>
/// <param name="Answers">Of <c>answers.jsonl</c>.</param>
/// <param name="Unanswerable">Of <c>unanswerable.jsonl</c>.</param>
public sealed record SuiteSelection(int? Retrieval = null, int? Answers = null, int? Unanswerable = null);

/// <summary>
/// A suite (design 10 §7): the corpus it runs on, relative to the suite file, how many passages retrieval returns, and the
/// cases it takes. <c>tests/eval/suites/mvp.json</c> is the subset the pull-request job runs; <c>full.json</c> takes all.
/// </summary>
/// <param name="Name">The suite's name, under which its baseline is kept.</param>
/// <param name="Corpus">The corpus folder, relative to the suite file.</param>
/// <param name="K">The k of recall@k and nDCG@k, and the number of passages retrieval returns.</param>
/// <param name="Select">The cases taken.</param>
/// <param name="Language">The language of the corpus, which its dataset is made in: Chinese for the CJK suite (WP-5.14).</param>
/// <param name="Search">The search store the suite runs on unless a run names one: the CJK suite needs a store that analyses Chinese.</param>
public sealed record EvaluationSuite(string Name, string Corpus, int K = 10, SuiteSelection? Select = null, string Language = "en", string? Search = null)
{
    /// <summary>How suites, cases, reports and baselines are written: the web's names, indented, without nulls.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Reads a suite file; its corpus becomes a full path.</summary>
    public static EvaluationSuite Load(string path)
    {
        var suite = JsonSerializer.Deserialize<EvaluationSuite>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"{path} holds no suite.");
        if (string.IsNullOrWhiteSpace(suite.Name) || suite.K < 1)
        {
            throw new InvalidDataException($"{path}: a suite has a name and a k of at least 1.");
        }

        return suite with { Corpus = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, suite.Corpus)) };
    }
}

/// <summary>The corpus a suite runs on: its documents and its question sets, as <c>tests/fixtures/corpus</c> holds them.</summary>
/// <param name="Folder">The corpus folder.</param>
/// <param name="Documents">The documents' full paths, in name order.</param>
/// <param name="Retrieval">The retrieval cases.</param>
/// <param name="Answers">The answer cases.</param>
/// <param name="Unanswerable">The unanswerable cases.</param>
/// <param name="Language">The language of the corpus.</param>
public sealed record Corpus(string Folder, IReadOnlyList<string> Documents, IReadOnlyList<RetrievalCase> Retrieval, IReadOnlyList<AnswerCase> Answers, IReadOnlyList<UnanswerableCase> Unanswerable, string Language = "en")
{
    /// <summary>The folder under the corpus that holds the documents.</summary>
    public const string DocumentsFolder = "documents";

    /// <summary>Reads the corpus of a suite, with the cases the suite selects.</summary>
    public static Corpus Load(EvaluationSuite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        var folder = suite.Corpus;
        var documents = Directory.GetFiles(Path.Combine(folder, DocumentsFolder)).Order(StringComparer.Ordinal).ToList();
        var select = suite.Select ?? new SuiteSelection();
        return new Corpus(
            folder,
            documents,
            Take(Lines<RetrievalCase>(Path.Combine(folder, "retrieval.jsonl")), select.Retrieval),
            Take(Lines<AnswerCase>(Path.Combine(folder, "answers.jsonl")), select.Answers),
            Take(Lines<UnanswerableCase>(Path.Combine(folder, "unanswerable.jsonl")), select.Unanswerable),
            suite.Language);
    }

    /// <summary>
    /// The corpus's hash: of every document's name and content, so that a corpus ingested once is reused while it is the
    /// same, and ingested again once any document changes.
    /// </summary>
    public string Hash()
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var document in Documents)
        {
            hash.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(document) + "\n"));
            hash.AppendData(File.ReadAllBytes(document));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static List<T> Take<T>(List<T> items, int? count) => count is { } taken ? [.. items.Take(taken)] : items;

    private static List<T> Lines<T>(string path) =>
        File.Exists(path)
            ? [.. File.ReadLines(path).Where(line => line.Trim().Length > 0).Select(line => JsonSerializer.Deserialize<T>(line, EvaluationSuite.Json)!)]
            : [];
}

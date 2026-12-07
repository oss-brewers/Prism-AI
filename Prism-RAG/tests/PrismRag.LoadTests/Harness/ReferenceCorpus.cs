using System.Globalization;
using System.Net;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace PrismRag.LoadTests.Harness;

/// <summary>
/// The shape of a reference corpus (product document 03, the reference corpus): how many workspaces, documents in
/// each, and sections in each document, one section the size of one chunk of the load datasets' chunker.
/// </summary>
/// <param name="Name">Its name, which the reports and the datasets carry.</param>
/// <param name="Workspaces">How many workspaces it is spread over.</param>
/// <param name="DocumentsPerWorkspace">Documents in each workspace.</param>
/// <param name="ChunksPerDocument">Sections in each document, one chunk each.</param>
/// <param name="Dimensions">The width of the embedding vectors.</param>
/// <param name="Seed">The seed of the generator: the same seed writes the same bytes.</param>
public sealed record ReferenceCorpusSpec(string Name, int Workspaces, int DocumentsPerWorkspace, int ChunksPerDocument, int Dimensions = 1_024, int Seed = 20_261_206)
{
    /// <summary>10,000 documents and 2 million chunks of 1,024 dimensions in one workspace.</summary>
    public static ReferenceCorpusSpec Reference { get; } = new("reference", 1, 10_000, 200);

    /// <summary>The multi-tenant variant: 50 workspaces of 40,000 chunks each.</summary>
    public static ReferenceCorpusSpec MultiTenant { get; } = new("multi-tenant", 50, 200, 200);

    /// <summary>The MVP's corpus of 100,000 chunks, at which R1 holds NFR-PERF-001 and 002 (roadmap E1-3, WP-4.12's R1 load scenario).</summary>
    public static ReferenceCorpusSpec R1 { get; } = new("r1", 1, 500, 200);

    /// <summary>5 million chunks, at which the PostgreSQL search store must still hold NFR-PERF-001 (NFR-SCALE-004).</summary>
    public static ReferenceCorpusSpec PostgresScale { get; } = new("postgres-scale", 1, 25_000, 200);

    /// <summary>The corpus of the name given: <c>reference</c>, <c>r1</c> or <c>postgres-scale</c>.</summary>
    /// <exception cref="ArgumentException">The name is not a corpus.</exception>
    public static ReferenceCorpusSpec Named(string name) => name?.Trim().ToUpperInvariant() switch
    {
        "REFERENCE" => Reference,
        "R1" => R1,
        "POSTGRES-SCALE" => PostgresScale,
        _ => throw new ArgumentException($"The corpus is reference, r1 or postgres-scale, not '{name}'.", nameof(name)),
    };

    /// <summary>Every document.</summary>
    public int Documents => Workspaces * DocumentsPerWorkspace;

    /// <summary>Every chunk the corpus is written to make.</summary>
    public long Chunks => (long)Documents * ChunksPerDocument;

    /// <summary>The same corpus at another size, for a run on a smaller machine.</summary>
    /// <param name="documents">Documents in each workspace.</param>
    /// <param name="chunksPerDocument">Sections in each document.</param>
    /// <param name="workspaces">Workspaces; the corpus's own when not given.</param>
    public ReferenceCorpusSpec Scaled(int documents, int chunksPerDocument, int? workspaces = null) => this with
    {
        Name = string.Create(CultureInfo.InvariantCulture, $"{Name}-{documents}x{chunksPerDocument}"),
        Workspaces = workspaces ?? Workspaces,
        DocumentsPerWorkspace = documents,
        ChunksPerDocument = chunksPerDocument,
    };
}

/// <summary>One document of a corpus.</summary>
/// <param name="Workspace">The workspace it belongs to, from 0.</param>
/// <param name="FileName">Its file name, whose extension is its format.</param>
/// <param name="Content">Its bytes.</param>
/// <param name="Code">The word only it carries, in every section, which questions about it name.</param>
/// <param name="Sections">Its sections, one chunk each.</param>
/// <param name="Pages">Its pages: one a section for a PDF, one for any other format.</param>
public sealed record CorpusDocument(int Workspace, string FileName, byte[] Content, string Code, int Sections, int Pages);

/// <summary>A question of a load run, and the workspace whose corpus answers it.</summary>
/// <param name="Workspace">The workspace, from 0.</param>
/// <param name="Text">The question.</param>
public sealed record CorpusQuestion(int Workspace, string Text);

/// <summary>
/// Writes a reference corpus (WP-9.9): synthetic, licence-free text in the formats the shipped parsers read, mixed PDF,
/// Office, HTML, Markdown and plain text, written lazily one document at a time so that the full corpus never sits in
/// memory. Each section is about 90 words, one chunk of a dataset whose chunk size is <see cref="ChunkSize"/> tokens; each
/// document carries a code word of its own in every section, so that a question naming it has keyword and vector hits.
/// Words are drawn from a vocabulary of <see cref="VocabularySize"/> with the long tail of text (Zipf's law): function
/// words in every chunk, a question's own words in few, so that keyword search meets the selectivity it meets on real
/// documents rather than a handful of words that every chunk holds.
/// </summary>
public static class ReferenceCorpus
{
    /// <summary>The chunk size, in tokens, of the datasets a corpus is ingested into.</summary>
    public const int ChunkSize = 128;

    /// <summary>The words of the vocabulary, the commonest first.</summary>
    public const int VocabularySize = 20_000;

    /// <summary>Zipf's exponent for text.</summary>
    private const double Exponent = 1.07;

    /// <summary>The rank from which a word is rare enough for a question: in under one chunk in a hundred.</summary>
    private const int QuestionRank = 1_000;

    /// <summary>The formats, in turn.</summary>
    private static readonly string[] _formats = [".pdf", ".docx", ".html", ".md", ".txt"];

    // The commonest words of English text, which the English analyser drops; then the domain's words.
    private static readonly string[] _function =
    [
        "the", "of", "and", "to", "in", "a", "is", "for", "on", "with", "as", "by", "at", "from", "that", "this", "it", "be",
        "are", "was", "or", "an", "its", "which", "per", "each", "all", "under", "over", "after",
    ];

    private static readonly string[] _words =
    [
        "grid", "turbine", "battery", "tariff", "storage", "inverter", "substation", "forecast", "demand", "supply",
        "capacity", "frequency", "voltage", "outage", "reserve", "contract", "auction", "carbon", "hydrogen", "network",
        "transformer", "feeder", "meter", "consumer", "producer", "market", "price", "settlement", "balancing", "dispatch",
        "ramp", "peak", "baseload", "interconnector", "cable", "pylon", "switchgear", "protection", "relay", "fault",
        "maintenance", "inspection", "survey", "permit", "licence", "regulator", "audit", "report", "budget", "invoice",
        "warranty", "supplier", "schedule", "milestone", "risk", "register", "owner", "action", "review", "approval",
        "harbour", "valley", "ridge", "coast", "moor", "estuary", "quarry", "orchard", "meadow", "village",
        "council", "committee", "trustee", "auditor", "engineer", "operator", "planner", "analyst", "manager", "clerk",
        "quarterly", "annual", "monthly", "weekly", "daily", "seasonal", "nominal", "measured", "expected", "agreed",
        "north", "south", "east", "west", "upper", "lower", "inner", "outer", "first", "second",
    ];

    private static readonly string[] _verbs =
    [
        "records", "reports", "measures", "approves", "reviews", "schedules", "replaces", "inspects", "connects", "balances",
        "forecasts", "settles", "registers", "audits", "maintains", "extends", "reduces", "raises", "limits", "confirms",
    ];

    // The vocabulary, commonest first: function words, the domain's words, then made-up words of two to four syllables.
    private static readonly string[] _vocabulary = Vocabulary();

    private static readonly Dictionary<string, int> _ranks = _vocabulary.Select((word, rank) => (word, rank)).ToDictionary(item => item.word, item => item.rank, StringComparer.Ordinal);

    // The cumulative probabilities of the ranks, which a draw searches.
    private static readonly double[] _cumulative = Cumulative();

    /// <summary>The documents of the corpus, workspace by workspace, written as they are enumerated.</summary>
    public static IEnumerable<CorpusDocument> Generate(ReferenceCorpusSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        for (var workspace = 0; workspace < spec.Workspaces; workspace++)
        {
            for (var index = 0; index < spec.DocumentsPerWorkspace; index++)
            {
                var number = (workspace * spec.DocumentsPerWorkspace) + index;
                yield return Document(spec.Seed, workspace, number, _formats[number % _formats.Length], spec.ChunksPerDocument);
            }
        }
    }

    /// <summary>Text PDFs alone, of the pages given: the documents of the ingestion throughput (NFR-PERF-010).</summary>
    public static IEnumerable<CorpusDocument> TextPdfs(int count, int pages, int seed)
    {
        for (var number = 0; number < count; number++)
        {
            yield return Document(seed, 0, number, ".pdf", pages);
        }
    }

    /// <summary>One small Markdown document of its own, such as an upload of a burst.</summary>
    public static CorpusDocument Markdown(int number, int sections, int seed) => Document(seed, 0, number, ".md", sections);

    /// <summary>
    /// Questions drawn from the corpus: each names the code of a document and two rare words of its first section, as a
    /// person asks about what a document says.
    /// </summary>
    public static IEnumerable<CorpusQuestion> Questions(ReferenceCorpusSpec spec, int count)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var random = new Random(spec.Seed ^ 0x5eed);
        for (var index = 0; index < count; index++)
        {
            var workspace = random.Next(spec.Workspaces);
            var number = (workspace * spec.DocumentsPerWorkspace) + random.Next(spec.DocumentsPerWorkspace);

            // The document's first section, drawn again as the document drew it.
            var drawn = DocumentRandom(spec.Seed, number);
            _ = Title(drawn, Code(spec.Seed, number));
            var words = Section(drawn, Code(spec.Seed, number)).Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries)
                .Where(word => _ranks.TryGetValue(word, out var rank) && rank >= QuestionRank).Distinct(StringComparer.Ordinal).ToList();
            if (words.Count < 2)
            {
                words = [.. _words.Take(2)];
            }

            var first = words[random.Next(words.Count)];
            var second = words.Where(word => word != first).ElementAt(random.Next(words.Count - 1));
            yield return new CorpusQuestion(workspace, $"What does {Code(spec.Seed, number)} say about the {first} {second}?");
        }
    }

    /// <summary>The code word of a document.</summary>
    public static string Code(int seed, int number) => string.Create(CultureInfo.InvariantCulture, $"ref{(seed % 1000):D3}x{number:D6}");

    /// <summary>
    /// A passage of about 90 words naming the code given, drawn as a section of a corpus document is: the text of a chunk
    /// of the scale corpus (WP-10.4), which is written straight to a search store and so needs no document around it.
    /// </summary>
    public static string Passage(Random random, string code)
    {
        ArgumentNullException.ThrowIfNull(random);
        return Section(random, code);
    }

    /// <summary>A document title naming the code given, drawn as a corpus document's is.</summary>
    public static string DocumentTitle(Random random, string code)
    {
        ArgumentNullException.ThrowIfNull(random);
        return Title(random, code);
    }

    /// <summary>The distinct words of a text rare enough for a question to name: each in under one chunk in a hundred.</summary>
    public static IReadOnlyList<string> RareWords(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. text.Split([' ', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => _ranks.TryGetValue(word, out var rank) && rank >= QuestionRank)
            .Distinct(StringComparer.Ordinal)];
    }

    private static CorpusDocument Document(int seed, int workspace, int number, string format, int sections)
    {
        var random = DocumentRandom(seed, number);
        var code = Code(seed, number);
        var title = Title(random, code);
        var body = new List<(string Heading, string Text)>(sections);
        for (var section = 0; section < sections; section++)
        {
            body.Add((string.Create(CultureInfo.InvariantCulture, $"Section {section + 1} of {code}"), Section(random, code)));
        }

        var name = string.Create(CultureInfo.InvariantCulture, $"w{workspace:D2}-{number:D6}{format}");
        var content = format switch
        {
            ".pdf" => Pdf(title, body),
            ".docx" => Docx(title, body),
            ".html" => Encoding.UTF8.GetBytes(Html(title, body)),
            ".md" => Encoding.UTF8.GetBytes(Markdown(title, body)),
            _ => Encoding.UTF8.GetBytes(PlainText(title, body)),
        };
        return new CorpusDocument(workspace, name, content, code, sections, format == ".pdf" ? sections : 1);
    }

    // HashCode is seeded per process; the corpus must be the same on every machine.
    private static Random DocumentRandom(int seed, int number) => new(unchecked((seed * 1_000_003) + number));

    private static string Title(Random random, string code) =>
        string.Create(CultureInfo.InvariantCulture, $"{Capital(_words[random.Next(_words.Length)])} {_words[random.Next(_words.Length)]} record {code}");

    // A word drawn by its rank's share of text.
    private static string Draw(Random random)
    {
        var index = Array.BinarySearch(_cumulative, random.NextDouble());
        return _vocabulary[Math.Min(_vocabulary.Length - 1, index < 0 ? ~index : index)];
    }

    private static string[] Vocabulary()
    {
        var words = new List<string>(VocabularySize);
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var word in _function.Concat(_words).Concat(_verbs))
        {
            if (known.Add(word))
            {
                words.Add(word);
            }
        }

        const string Consonants = "bdfgklmnprstvz";
        const string Vowels = "aeiou";
        var random = new Random(1_007);
        while (words.Count < VocabularySize)
        {
            var word = new StringBuilder();
            for (var syllable = random.Next(2, 5); syllable > 0; syllable--)
            {
                word.Append(Consonants[random.Next(Consonants.Length)]).Append(Vowels[random.Next(Vowels.Length)]);
            }

            word.Append(Consonants[random.Next(Consonants.Length)]);
            if (known.Add(word.ToString()))
            {
                words.Add(word.ToString());
            }
        }

        return [.. words];
    }

    private static double[] Cumulative()
    {
        var weights = Enumerable.Range(1, _vocabulary.Length).Select(rank => 1 / Math.Pow(rank, Exponent)).ToArray();
        var total = weights.Sum();
        var cumulative = new double[weights.Length];
        var running = 0.0;
        for (var rank = 0; rank < weights.Length; rank++)
        {
            running += weights[rank] / total;
            cumulative[rank] = running;
        }

        return cumulative;
    }

    // About 90 words in six sentences, the code in the first.
    private static string Section(Random random, string code)
    {
        var text = new StringBuilder();
        for (var sentence = 0; sentence < 6; sentence++)
        {
            text.Append(sentence == 0 ? $"The {code} " : "The ")
                .Append(_words[random.Next(_words.Length)]).Append(' ')
                .Append(_verbs[random.Next(_verbs.Length)]);
            for (var word = 0; word < 11; word++)
            {
                text.Append(' ').Append(Draw(random));
            }

            text.Append(". ");
        }

        return text.ToString().TrimEnd();
    }

    private static string Capital(string word) => string.Concat(word[..1].ToUpperInvariant(), word[1..]);

    private static string Markdown(string title, List<(string Heading, string Text)> body) =>
        $"# {title}\n" + string.Concat(body.Select(section => $"\n## {section.Heading}\n\n{section.Text}\n"));

    private static string PlainText(string title, List<(string Heading, string Text)> body) =>
        $"{title}\n" + string.Concat(body.Select(section => $"\n{section.Heading}\n\n{section.Text}\n"));

    private static string Html(string title, List<(string Heading, string Text)> body) =>
        $"<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>{WebUtility.HtmlEncode(title)}</title></head><body>\n<h1>{WebUtility.HtmlEncode(title)}</h1>\n"
        + string.Concat(body.Select(section => $"<h2>{WebUtility.HtmlEncode(section.Heading)}</h2>\n<p>{WebUtility.HtmlEncode(section.Text)}</p>\n"))
        + "</body></html>\n";

    // A page a section: its heading, then its text in lines of about twelve words.
    private static byte[] Pdf(string title, List<(string Heading, string Text)> body)
    {
        var builder = new PdfDocumentBuilder();
        var regular = builder.AddStandard14Font(Standard14Font.Helvetica);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        for (var index = 0; index < body.Count; index++)
        {
            var page = builder.AddPage(PageSize.A4);
            var y = 770.0;
            if (index == 0)
            {
                page.AddText(title, 16, new PdfPoint(72, y), bold);
                y -= 28;
            }

            page.AddText(body[index].Heading, 13, new PdfPoint(72, y), bold);
            y -= 22;
            var words = body[index].Text.Split(' ');
            foreach (var line in words.Chunk(12))
            {
                page.AddText(string.Join(' ', line), 11, new PdfPoint(72, y), regular);
                y -= 14;
            }
        }

        return builder.Build();
    }

    private static byte[] Docx(string title, List<(string Heading, string Text)> body)
    {
        using var stream = new MemoryStream();
        using (var word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = word.AddMainDocumentPart();
            var content = new W.Body();
            content.Append(Paragraph(title, bold: true));
            foreach (var (heading, text) in body)
            {
                content.Append(Paragraph(heading, bold: true));
                content.Append(Paragraph(text, bold: false));
            }

            main.Document = new W.Document(content);
            main.Document.Save();
        }

        return stream.ToArray();
    }

    private static W.Paragraph Paragraph(string text, bool bold)
    {
        var run = new W.Run(new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        if (bold)
        {
            run.RunProperties = new W.RunProperties(new W.Bold());
        }

        return new W.Paragraph(run);
    }
}

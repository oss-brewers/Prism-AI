using System.Text;
using System.Text.Json;
using PrismRag.SharedKernel;

namespace PrismRag.Templates.Contracts;

/// <summary>The template a test runs (L04, section 8): a stored one by reference, or an unsaved document.</summary>
public sealed record TemplateTestTarget
{
    /// <summary>A reference, such as <c>supplier-contracts</c>, <c>supplier-contracts@3</c> or <c>builtin/general@1</c>.</summary>
    public string? Reference { get; init; }

    /// <summary>The kind of the referenced template; a document names its own.</summary>
    public string? Kind { get; init; }

    /// <summary>An unsaved document, which is validated and resolved as publishing would.</summary>
    public JsonElement? Document { get; init; }

    /// <summary>The name an unsaved document will be published under, which its model use is recorded under.</summary>
    public string? Name { get; init; }
}

/// <summary>
/// What a test runs on: a text, or a file's content in base64 with its name and media type; for a retrieval template, the
/// text is the question. A stored document or an uploaded blob is refused for now (the samples of L04, section 8, that
/// read a dataset come with C5.10).
/// </summary>
public sealed record TemplateTestSample
{
    /// <summary>A text, tested as a plain-text file.</summary>
    public string? Text { get; init; }

    /// <summary>A file's content, in base64.</summary>
    public string? Content { get; init; }

    /// <summary>The file's name.</summary>
    public string? FileName { get; init; }

    /// <summary>The file's media type.</summary>
    public string? MediaType { get; init; }

    /// <summary>A stored document's identifier (not yet supported).</summary>
    public string? Document { get; init; }

    /// <summary>An uploaded blob's hash (not yet supported).</summary>
    public string? Blob { get; init; }
}

/// <summary>A test of a template (<c>POST /templates:test</c>).</summary>
/// <param name="Template">The template.</param>
/// <param name="Sample">What it runs on.</param>
public sealed record TemplateTestRequest(TemplateTestTarget Template, TemplateTestSample Sample)
{
    /// <summary>The last stage to run, such as <c>chunk</c> or <c>extract</c>; all of them when left out.</summary>
    public string? StopAfter { get; init; }

    /// <summary>The results to return: <c>blocks</c>, <c>chunks</c>, <c>items</c>, <c>prompts</c>, <c>trace</c>.</summary>
    public IReadOnlyList<string> Include { get; init; } = [];

    /// <summary>The datasets a retrieval template's test searches, by identifier, when the template names none.</summary>
    public IReadOnlyList<string>? Datasets { get; init; }
}

/// <summary>Something a stage of a test met that did not stop it.</summary>
/// <param name="Code">Its code.</param>
/// <param name="Message">What happened.</param>
public sealed record TemplateTestWarning(string Code, string Message);

/// <summary>A stage of a test: how it ended, how long it took, what it counted and warned of, and its result.</summary>
/// <param name="Stage">The stage's name.</param>
/// <param name="Status"><c>succeeded</c>, <c>failed</c> or <c>skipped</c>.</param>
/// <param name="DurationMs">How long it took.</param>
public sealed record TemplateTestStage(string Stage, string Status, long DurationMs)
{
    /// <summary>What it counted.</summary>
    public IReadOnlyDictionary<string, long> Counters { get; init; } = new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>What it warned of.</summary>
    public IReadOnlyList<TemplateTestWarning> Warnings { get; init; } = [];

    /// <summary>The results the request included, each list cut to <see cref="TemplateTestLimits.Items"/>.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>Whether a list of the result was cut.</summary>
    public bool Truncated { get; init; }

    /// <summary>Why it failed.</summary>
    public string? Message { get; init; }
}

/// <summary>The model use of a test.</summary>
/// <param name="InputTokens">The tokens the model read.</param>
/// <param name="OutputTokens">The tokens it wrote.</param>
public sealed record TemplateTestUsage(long InputTokens, long OutputTokens);

/// <summary>What a test gave (L10, section 2).</summary>
/// <param name="Template">The template's name.</param>
/// <param name="Identity">Its identity, <c>sha256:…</c>.</param>
/// <param name="Stages">Its stages, in order.</param>
/// <param name="Usage">Its model use.</param>
public sealed record TemplateTestResponse(string Template, string Identity, IReadOnlyList<TemplateTestStage> Stages, TemplateTestUsage Usage);

/// <summary>A test, as the endpoint hands it to the runner of the template's kind.</summary>
/// <param name="Template">The resolved template.</param>
/// <param name="Sample">What it runs on.</param>
/// <param name="StopAfter">The last stage to run, or null.</param>
/// <param name="Include">The results to return.</param>
/// <param name="RunId">The test's run identifier, <c>template-test:…</c>, under which its model use is recorded.</param>
public sealed record TemplateTrial(ResolvedTemplate Template, TemplateTestSample Sample, string? StopAfter, IReadOnlySet<string> Include, string RunId)
{
    /// <summary>The datasets a retrieval template's test searches, when the template names none.</summary>
    public IReadOnlyList<string>? Datasets { get; init; }
}

/// <summary>Runs tests of one kind of template (L04, section 8). A module registers one for each kind it runs.</summary>
public interface ITemplateTrialRunner
{
    /// <summary>The kind it runs.</summary>
    TemplateKind Kind { get; }

    /// <summary>Runs the test; nothing of a dataset, the index or the document table is touched.</summary>
    /// <param name="trial">The test.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<Result<TemplateTestResponse>> RunAsync(TemplateTrial trial, CancellationToken cancellationToken);
}

/// <summary>The names of the results a test can include.</summary>
public static class TemplateTestIncludes
{
    /// <summary>The parsed document's blocks.</summary>
    public const string Blocks = "blocks";

    /// <summary>The chunks.</summary>
    public const string Chunks = "chunks";

    /// <summary>The extracted items.</summary>
    public const string Items = "items";

    /// <summary>The prompts the model was given, for the template's editors only.</summary>
    public const string Prompts = "prompts";

    /// <summary>What each step of a retrieval did.</summary>
    public const string Trace = "trace";

    /// <summary>Every name.</summary>
    public static IReadOnlyList<string> All { get; } = [Blocks, Chunks, Items, Prompts, Trace];
}

/// <summary>The size limits of a test.</summary>
public static class TemplateTestLimits
{
    /// <summary>The most entries of a list in a result.</summary>
    public const int Items = 50;

    /// <summary>The most characters of a text in a result.</summary>
    public const int Text = 2000;

    /// <summary>The largest sample, in bytes.</summary>
    public const int SampleBytes = 10 * 1024 * 1024;

    /// <summary>The tests a tenant may run in a minute.</summary>
    public const int PerMinute = 20;

    /// <summary>A text cut to <see cref="Text"/> characters.</summary>
    public static string Cut(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= Text ? text : text[..Text] + "…";
    }
}

/// <summary>The error codes of tests.</summary>
public static class TemplateTestErrorCodes
{
    /// <summary>The request is not a test that can run.</summary>
    public const string Invalid = "template.test_invalid";

    /// <summary>No runner tests templates of the kind in this host.</summary>
    public const string Unsupported = "template.test_unsupported";

    /// <summary>The tenant ran too many tests in the last minute.</summary>
    public const string RateLimited = "template.test_rate_limited";
}

/// <summary>A sample's bytes, name and media type.</summary>
/// <param name="Content">The bytes.</param>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type.</param>
public sealed record TemplateTestFile(ReadOnlyMemory<byte> Content, string FileName, string MediaType)
{
    /// <summary>The file a sample describes, or why it describes none.</summary>
    public static Result<TemplateTestFile> Of(TemplateTestSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (sample.Document is not null || sample.Blob is not null)
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, "A test runs on a text or a file's content for now; a stored document or an uploaded blob as a sample comes with C5.10.");
        }

        if (sample.Text is { } text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return bytes.Length > TemplateTestLimits.SampleBytes
                ? Error.Validation(TemplateTestErrorCodes.Invalid, "The sample is larger than 10 MiB.")
                : new TemplateTestFile(bytes, sample.FileName ?? "sample.txt", sample.MediaType ?? "text/plain");
        }

        if (sample.Content is { } content)
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(content);
            }
            catch (FormatException)
            {
                return Error.Validation(TemplateTestErrorCodes.Invalid, "The sample's content is not base64.");
            }

            if (bytes.Length > TemplateTestLimits.SampleBytes)
            {
                return Error.Validation(TemplateTestErrorCodes.Invalid, "The sample is larger than 10 MiB.");
            }

            return string.IsNullOrWhiteSpace(sample.FileName) || string.IsNullOrWhiteSpace(sample.MediaType)
                ? Error.Validation(TemplateTestErrorCodes.Invalid, "A file sample names its file name and media type.")
                : new TemplateTestFile(bytes, sample.FileName, sample.MediaType);
        }

        return Error.Validation(TemplateTestErrorCodes.Invalid, "The sample is a text or a file's content.");
    }
}

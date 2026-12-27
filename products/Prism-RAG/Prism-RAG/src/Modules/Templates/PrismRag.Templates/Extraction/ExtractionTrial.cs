using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.SharedKernel;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Extraction;

/// <summary>
/// Tests an extraction template (L04, section 8): the sample's text is cut into passages at blank lines, which stand in
/// for its chunks, and the extraction runs on them alone, its model use under the test's run. Nothing is cached or kept.
/// </summary>
internal sealed class ExtractionTrial(IExtractionService extraction, TimeProvider clock) : ITemplateTrialRunner
{
    /// <summary>The most passages a sample is cut into.</summary>
    public const int MaximumPassages = 500;

    public TemplateKind Kind => TemplateKind.Extraction;

    public async Task<Result<TemplateTestResponse>> RunAsync(TemplateTrial trial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        var file = TemplateTestFile.Of(trial.Sample);
        if (file.IsFailure)
        {
            return file.Error;
        }

        if (!IsText(file.Value.MediaType))
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, "An extraction template is tested on a text; test an ingestion template that names it to run it on a file.");
        }

        var started = clock.GetTimestamp();
        var sources = Passages(Encoding.UTF8.GetString(file.Value.Content.Span));
        var stages = new List<TemplateTestStage>
        {
            new("chunk", "succeeded", (long)clock.GetElapsedTime(started).TotalMilliseconds)
            {
                Counters = new Dictionary<string, long>(StringComparer.Ordinal) { ["chunks"] = sources.Count },
                Result = trial.Include.Contains(TemplateTestIncludes.Chunks)
                    ? JsonSerializer.SerializeToElement(new { chunks = sources.Take(TemplateTestLimits.Items).Select(source => new { id = source.Id, kind = source.Kind, text = TemplateTestLimits.Cut(source.Text) }) })
                    : null,
                Truncated = trial.Include.Contains(TemplateTestIncludes.Chunks) && sources.Count > TemplateTestLimits.Items,
            },
        };
        if (trial.StopAfter == "chunk")
        {
            return Answer(trial, stages, 0, 0);
        }

        started = clock.GetTimestamp();
        Result<ExtractionOutcome> outcome;
        try
        {
            outcome = await extraction.ExtractAsync(new ExtractionRequest(trial.Template.Name, sources)
            {
                Resolved = trial.Template,
                RunId = trial.RunId,
                Now = clock.GetUtcNow(),
                KeepPrompts = trial.Include.Contains(TemplateTestIncludes.Prompts),
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A model that refuses or fails is the test's finding, not the request's failure.
            stages.Add(new TemplateTestStage("extract", "failed", (long)clock.GetElapsedTime(started).TotalMilliseconds) { Message = exception.Message });
            return Answer(trial, stages, 0, 0);
        }

        var duration = (long)clock.GetElapsedTime(started).TotalMilliseconds;
        if (outcome.IsFailure)
        {
            stages.Add(new TemplateTestStage("extract", "failed", duration) { Message = outcome.Error.Message });
            return Answer(trial, stages, 0, 0);
        }

        var value = outcome.Value;
        var result = new JsonObject();
        if (trial.Include.Contains(TemplateTestIncludes.Items))
        {
            result["items"] = new JsonArray([.. value.Items.Take(TemplateTestLimits.Items).Select(item => (JsonNode?)new JsonObject
            {
                ["template"] = trial.Template.Name + "@" + trial.Template.Version,
                ["target"] = value.Target,
                ["value"] = item.Value.DeepClone(),
                ["sources"] = new JsonArray([.. item.Sources.Select(id => (JsonNode?)JsonValue.Create(id))]),
            })]);
        }

        if (trial.Include.Contains(TemplateTestIncludes.Prompts))
        {
            result["prompts"] = new JsonArray([.. value.Prompts.Take(TemplateTestLimits.Items).Select(prompt => (JsonNode?)JsonValue.Create(prompt))]);
        }

        stages.Add(new TemplateTestStage("extract", "succeeded", duration)
        {
            Counters = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["items"] = value.Items.Count,
                ["dropped"] = value.DroppedUnits,
                ["modelCalls"] = value.ModelCalls,
                ["refusedCalls"] = value.RefusedCalls,
            },
            Warnings = [.. value.Warnings.Select(warning => new TemplateTestWarning(warning.Code, warning.Message))],
            Result = result.Count == 0 ? null : JsonSerializer.SerializeToElement(result),
            Truncated = value.Items.Count > TemplateTestLimits.Items && trial.Include.Contains(TemplateTestIncludes.Items),
        });
        return Answer(trial, stages, value.InputTokens, value.OutputTokens);
    }

    /// <summary>The passages of a text: its paragraphs, at blank lines, as sources <c>p1</c>, <c>p2</c>, ….</summary>
    internal static IReadOnlyList<ExtractionSource> Passages(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var headings = new List<string>();
        var passages = new List<ExtractionSource>();
        foreach (var paragraph in text.ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (paragraph.StartsWith('#'))
            {
                // A Markdown heading: the passages after it are under it.
                var level = paragraph.TakeWhile(character => character == '#').Count();
                headings = [.. headings.Take(level - 1), paragraph.Split('\n', 2)[0].TrimStart('#').Trim()];
            }

            passages.Add(new ExtractionSource("p" + (passages.Count + 1), paragraph) { HeadingPath = [.. headings] });
            if (passages.Count == MaximumPassages)
            {
                break;
            }
        }

        return passages;
    }

    private static bool IsText(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mediaType is "application/json" or "application/xml" or "application/x-yaml" or "application/yaml";

    private static TemplateTestResponse Answer(TemplateTrial trial, IReadOnlyList<TemplateTestStage> stages, long input, long output) =>
        new(trial.Template.Name, "sha256:" + trial.Template.Identity, stages, new TemplateTestUsage(input, output));
}

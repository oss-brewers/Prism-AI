using System.Diagnostics;
using System.Text.Json;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Templates.Contracts;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// Tests a retrieval template (L04, section 8; C5.1): the sample's text is the question, the template is resolved as a
/// retrieval would resolve it (with the datasets the request names when the template names none), and the retrieval runs
/// through its strategy with the trace. Nothing is kept; the retrieval's model use is that of any retrieval.
/// </summary>
internal sealed class RetrievalTrial(IRetrievalService retrieval) : ITemplateTrialRunner
{
    public TemplateKind Kind => TemplateKind.Retrieval;

    public async Task<Result<TemplateTestResponse>> RunAsync(TemplateTrial trial, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(trial);
        if (string.IsNullOrWhiteSpace(trial.Sample.Text))
        {
            return Error.Validation(TemplateTestErrorCodes.Invalid, "A retrieval template is tested with a question, as the sample's text.");
        }

        var datasets = new List<DatasetId>();
        foreach (var named in trial.Datasets ?? [])
        {
            if (!DatasetId.TryParse(named, out var id))
            {
                return Error.Validation(TemplateTestErrorCodes.Invalid, $"'{named}' is not a dataset identifier.");
            }

            datasets.Add(id);
        }

        if (retrieval is not RetrievalService service)
        {
            return Error.NotImplemented(TemplateTestErrorCodes.Unsupported, "This host's retrieval service cannot test a template.");
        }

        var clock = Stopwatch.StartNew();
        var answered = await service.RetrieveAsync(new RetrievalRequest(trial.Sample.Text, datasets) { IncludeTrace = true }, trial.Template, cancellationToken).ConfigureAwait(false);
        var duration = clock.ElapsedMilliseconds;
        if (answered.IsFailure)
        {
            return answered.Error.Kind == ErrorKind.Validation
                ? answered.Error
                : new TemplateTestResponse(trial.Template.Name, "sha256:" + trial.Template.Identity, [new TemplateTestStage("retrieve", "failed", duration) { Message = answered.Error.Message }], new TemplateTestUsage(0, 0));
        }

        var response = answered.Value;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (trial.Include.Contains(TemplateTestIncludes.Chunks))
        {
            result["chunks"] = response.Chunks.Take(TemplateTestLimits.Items).Select(chunk => new
            {
                id = chunk.Id,
                kind = chunk.Kind,
                text = TemplateTestLimits.Cut(chunk.Text),
                document = chunk.DocumentName,
                relevance = chunk.Relevance,
                via = chunk.Via,
            });
        }

        if (trial.Include.Contains(TemplateTestIncludes.Trace) && response.Trace is { } trace)
        {
            result["trace"] = new { query = trace.Query, steps = trace.Steps.Select(step => new { id = step.Id, order = step.Order, durationMs = step.DurationMs, candidates = step.Candidates, notes = step.Notes }) };
        }

        var stage = new TemplateTestStage("retrieve", "succeeded", duration)
        {
            Counters = new Dictionary<string, long>(StringComparer.Ordinal) { ["chunks"] = response.Chunks.Count, ["total"] = response.Total, ["documents"] = response.Documents.Count },
            Warnings = response.Completeness.Partial ? [new TemplateTestWarning("retrieval.partial", $"The strategy '{response.Strategy}' stopped at its bound '{response.Completeness.Bound}'.")] : [],
            Result = result.Count == 0 ? null : JsonSerializer.SerializeToElement(result),
            Truncated = trial.Include.Contains(TemplateTestIncludes.Chunks) && response.Chunks.Count > TemplateTestLimits.Items,
        };
        return new TemplateTestResponse(trial.Template.Name, "sha256:" + trial.Template.Identity, [stage], new TemplateTestUsage(0, 0));
    }
}

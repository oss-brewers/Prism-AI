using Microsoft.EntityFrameworkCore;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Evaluation;

/// <summary>
/// Evaluation sets, their runs and saved queries (FR-RET-021, FR-RET-022; design document 06, section 18). A set belongs
/// to a dataset, whose permission the route checks before any of these runs. A run retrieves every case's question with
/// the settings given, as the caller, and keeps the metrics and each case's results as the set's history; two runs are
/// compared case by case. A comparison of two settings retrieves one question with each, chunk by chunk.
/// </summary>
internal sealed class EvaluationSets(RetrievalDbContext context, IRetrievalService retrieval, TimeProvider clock, IServiceProvider? services = null)
{
    /// <summary>The depth of a run's metrics when none is asked for.</summary>
    public const int DefaultK = 10;

    /// <summary>The deepest a run's metrics are taken.</summary>
    public const int MaximumK = 50;

    /// <summary>The most runs a history lists.</summary>
    public const int MaximumHistory = 100;

    private static readonly Error _notFound = Error.NotFound(EvaluationErrors.NotFound, "The evaluation set, its run or the saved query does not exist, or you cannot see it.");

    public async Task<IReadOnlyList<EvaluationSetDto>> ListAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        var sets = await context.EvaluationSets.AsNoTracking().Where(set => set.DatasetId == dataset).OrderBy(set => set.Name).ThenBy(set => set.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = sets.Select(set => set.Id).ToList();
        var runs = await context.EvaluationRuns.AsNoTracking().Where(run => ids.Contains(run.SetId)).GroupBy(run => run.SetId)
            .Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(entry => entry.Key, entry => entry.Count, cancellationToken).ConfigureAwait(false);
        return [.. sets.Select(set => Dto(set, runs.GetValueOrDefault(set.Id)))];
    }

    public async Task<Result<EvaluationSetDto>> GetAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken) =>
        await FindAsync(dataset, id, tracked: false, cancellationToken).ConfigureAwait(false) is { } set
            ? Dto(set, await context.EvaluationRuns.CountAsync(run => run.SetId == id, cancellationToken).ConfigureAwait(false))
            : _notFound;

    public async Task<Result<EvaluationSetDto>> CreateAsync(DatasetId dataset, EvaluationSetRequest request, CancellationToken cancellationToken)
    {
        if (Problem(request) is { } invalid)
        {
            return invalid;
        }

        var now = clock.GetUtcNow();
        var set = new EvaluationSet { Id = IdFactory.System.NewGuid(), DatasetId = dataset, Name = request.Name.Trim(), Cases = Cases(request), CreatedAt = now, UpdatedAt = now };
        context.EvaluationSets.Add(set);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(set, 0);
    }

    public async Task<Result<EvaluationSetDto>> ReplaceAsync(DatasetId dataset, Guid id, EvaluationSetRequest request, CancellationToken cancellationToken)
    {
        if (Problem(request) is { } invalid)
        {
            return invalid;
        }

        if (await FindAsync(dataset, id, tracked: true, cancellationToken).ConfigureAwait(false) is not { } set)
        {
            return _notFound;
        }

        set.Name = request.Name.Trim();
        set.Cases = Cases(request);
        set.UpdatedAt = clock.GetUtcNow();
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(set, await context.EvaluationRuns.CountAsync(run => run.SetId == id, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Deletes a set with its runs.</summary>
    public async Task<Result> DeleteAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(dataset, id, tracked: true, cancellationToken).ConfigureAwait(false) is not { } set)
        {
            return _notFound;
        }

        context.EvaluationSets.Remove(set);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>Runs every case of a set with the settings given, and keeps the run.</summary>
    public async Task<Result<EvaluationRunDto>> RunAsync(DatasetId dataset, Guid id, EvaluationRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var k = request.K ?? DefaultK;
        if (k is < 1 or > MaximumK)
        {
            return Invalid("k", $"The depth of the metrics is 1 to {MaximumK}.");
        }

        if (await FindAsync(dataset, id, tracked: false, cancellationToken).ConfigureAwait(false) is not { } set)
        {
            return _notFound;
        }

        var settings = request.Settings ?? RetrievalSettings.Default;
        var checkedSettings = await retrieval.CheckAsync([dataset], settings, cancellationToken).ConfigureAwait(false);
        if (checkedSettings.IsFailure)
        {
            return checkedSettings.Error;
        }

        // The page holds at least the depth of the metrics. The run retrieves, and answers, under its template and strategy (C5.9).
        // Under a template the page is the template's: a request may only narrow it.
        var asked = settings.TopN >= k || request.Template is not null ? settings : settings with { TopN = k };
        var started = clock.GetTimestamp();
        var answers = request.Answers ? services?.GetService(typeof(IAnswerService)) as IAnswerService : null;
        var measurer = new AnswerMeasurer(services?.GetService(typeof(PrismRag.Abstractions.Models.IModelResolver)) as PrismRag.Abstractions.Models.IModelResolver, services?.GetService(typeof(PrismRag.Abstractions.Documents.ITextAnalyzer)) as PrismRag.Abstractions.Documents.ITextAnalyzer);
        var measures = new List<AnswerMeasures>();
        var strategy = request.Strategy;
        long answerTokens = 0;
        var results = new List<EvaluationCaseResult>(set.Cases.Count);
        for (var index = 0; index < set.Cases.Count; index++)
        {
            var item = set.Cases[index];
            var question = new RetrievalRequest(item.Question, [dataset]) { Settings = asked, Template = request.Template, Strategy = request.Strategy };
            var found = await retrieval.RetrieveAsync(question, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure)
            {
                return found.Error;
            }

            strategy = found.Value.Strategy;
            var result = EvaluationScoring.Score(index, item, found.Value.Chunks, k);
            if (answers is not null)
            {
                var answered = await AnswerAsync(answers, question with { Settings = settings }, cancellationToken).ConfigureAwait(false);
                if (answered.IsFailure)
                {
                    return answered.Error;
                }

                var (measured, tokens) = answered.Value;
                var measure = await measurer.MeasureAsync(item, measured, cancellationToken).ConfigureAwait(false);
                measures.Add(measure);
                answerTokens += tokens;
                result = result with { Answer = measured.Text, Measures = measure, Tokens = tokens };
            }

            results.Add(result);
        }

        var run = new EvaluationRun
        {
            Id = IdFactory.System.NewGuid(),
            SetId = set.Id,
            Settings = settings,
            Metrics = EvaluationScoring.Mean(results, k),
            Cases = results,
            Strategy = strategy ?? "hybrid",
            Template = request.Template,
            Answers = AnswerMeasurer.Mean(measures, measurer.Grader),
            Cost = new EvaluationCost(results.Count, answerTokens, measurer.Tokens, (long)clock.GetElapsedTime(started).TotalMilliseconds),
            RanAt = clock.GetUtcNow(),
        };
        context.EvaluationRuns.Add(run);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(run);
    }

    /// <summary>The runs of a set, the latest first.</summary>
    public async Task<Result<IReadOnlyList<EvaluationRunDto>>> HistoryAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(dataset, id, tracked: false, cancellationToken).ConfigureAwait(false) is null)
        {
            return _notFound;
        }

        var runs = await context.EvaluationRuns.AsNoTracking().Where(run => run.SetId == id).OrderByDescending(run => run.RanAt).ThenByDescending(run => run.Id).Take(MaximumHistory)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return runs.Select(Dto).ToList();
    }

    public async Task<Result<EvaluationRunDto>> GetRunAsync(DatasetId dataset, Guid id, Guid runId, CancellationToken cancellationToken) =>
        await RunOfAsync(dataset, id, runId, cancellationToken).ConfigureAwait(false) is { } run ? Dto(run) : _notFound;

    /// <summary>Two runs of a set side by side, each case with its rank delta.</summary>
    public async Task<Result<EvaluationComparisonDto>> CompareAsync(DatasetId dataset, Guid id, Guid first, Guid other, CancellationToken cancellationToken)
    {
        if (await RunOfAsync(dataset, id, first, cancellationToken).ConfigureAwait(false) is not { } baseRun
            || await RunOfAsync(dataset, id, other, cancellationToken).ConfigureAwait(false) is not { } otherRun)
        {
            return _notFound;
        }

        return new EvaluationComparisonDto(baseRun.Id, otherRun.Id, baseRun.Metrics, otherRun.Metrics, EvaluationScoring.Deltas(baseRun.Cases, otherRun.Cases));
    }

    public async Task<IReadOnlyList<SavedQueryDto>> SavedQueriesAsync(DatasetId dataset, CancellationToken cancellationToken) =>
        [.. (await context.SavedQueries.AsNoTracking().Where(query => query.DatasetId == dataset).OrderBy(query => query.Name).ThenBy(query => query.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(Dto)];

    public async Task<Result<SavedQueryDto>> SaveQueryAsync(DatasetId dataset, SavedQueryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > SavedQuery.MaximumNameLength)
        {
            return Invalid("name", $"A saved query is named in 1 to {SavedQuery.MaximumNameLength} characters.");
        }

        if (string.IsNullOrWhiteSpace(request.Question) || request.Question.Length > EvaluationSet.MaximumQuestionLength)
        {
            return Invalid("question", $"A saved query asks a question of at most {EvaluationSet.MaximumQuestionLength} characters.");
        }

        var settings = request.Settings ?? RetrievalSettings.Default;
        var checkedSettings = await retrieval.CheckAsync([dataset], settings, cancellationToken).ConfigureAwait(false);
        if (checkedSettings.IsFailure)
        {
            return checkedSettings.Error;
        }

        var query = new SavedQuery { Id = IdFactory.System.NewGuid(), DatasetId = dataset, Name = request.Name.Trim(), Question = request.Question.Trim(), Settings = settings, CreatedAt = clock.GetUtcNow() };
        context.SavedQueries.Add(query);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(query);
    }

    public async Task<Result> DeleteQueryAsync(DatasetId dataset, Guid id, CancellationToken cancellationToken)
    {
        if (await context.SavedQueries.FirstOrDefaultAsync(query => query.Id == id && query.DatasetId == dataset, cancellationToken).ConfigureAwait(false) is not { } query)
        {
            return _notFound;
        }

        context.SavedQueries.Remove(query);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>One question retrieved with two settings: every chunk either returned, by its best rank, with the places it moved.</summary>
    public async Task<Result<RetrievalComparisonDto>> CompareSettingsAsync(RetrievalComparisonRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.First is null || request.Second is null)
        {
            return Invalid("settings", "Give both settings to compare.");
        }

        var first = await retrieval.RetrieveAsync(new RetrievalRequest(request.Question, request.Datasets ?? []) { Settings = request.First }, cancellationToken).ConfigureAwait(false);
        if (first.IsFailure)
        {
            return first.Error;
        }

        var second = await retrieval.RetrieveAsync(new RetrievalRequest(request.Question, request.Datasets ?? []) { Settings = request.Second }, cancellationToken).ConfigureAwait(false);
        if (second.IsFailure)
        {
            return second.Error;
        }

        return new RetrievalComparisonDto(Changes(first.Value.Chunks, second.Value.Chunks));
    }

    /// <summary>The chunks of two rankings by their best rank, each with both ranks and the places it rose in the second.</summary>
    public static IReadOnlyList<ChunkRankChange> Changes(IReadOnlyList<RankedChunk> first, IReadOnlyList<RankedChunk> second)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        var firstRanks = first.Select((chunk, at) => (chunk.Id, Rank: at + 1)).GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First().Rank, StringComparer.Ordinal);
        var secondRanks = second.Select((chunk, at) => (chunk.Id, Rank: at + 1)).GroupBy(entry => entry.Id).ToDictionary(group => group.Key, group => group.First().Rank, StringComparer.Ordinal);
        return [.. first.Concat(second).DistinctBy(chunk => chunk.Id)
            .Select(chunk =>
            {
                int? before = firstRanks.TryGetValue(chunk.Id, out var a) ? a : null;
                int? after = secondRanks.TryGetValue(chunk.Id, out var b) ? b : null;
                return new ChunkRankChange(chunk.Id, chunk.Text, chunk.DocumentName, before, after, before is { } x && after is { } y ? x - y : null);
            })
            .OrderBy(change => Math.Min(change.FirstRank ?? int.MaxValue, change.SecondRank ?? int.MaxValue))
            .ThenBy(change => change.Chunk, StringComparer.Ordinal)];
    }

    /// <summary>The first field of an evaluation set out of its range, or null.</summary>
    public static ValidationError? Problem(EvaluationSetRequest? request)
    {
        if (request is null)
        {
            return Invalid("name", "Send the evaluation set.");
        }

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > EvaluationSet.MaximumNameLength)
        {
            return Invalid("name", $"An evaluation set is named in 1 to {EvaluationSet.MaximumNameLength} characters.");
        }

        if (request.Cases is not { Count: > 0 and <= EvaluationSet.MaximumCases })
        {
            return Invalid("cases", $"An evaluation set has 1 to {EvaluationSet.MaximumCases} cases.");
        }

        for (var at = 0; at < request.Cases.Count; at++)
        {
            var evaluationCase = request.Cases[at];
            if (evaluationCase is null || string.IsNullOrWhiteSpace(evaluationCase.Question) || evaluationCase.Question.Length > EvaluationSet.MaximumQuestionLength)
            {
                return Invalid($"cases[{at}].question", $"A case asks a question of at most {EvaluationSet.MaximumQuestionLength} characters.");
            }

            var documents = evaluationCase.Documents ?? [];
            var passages = evaluationCase.Passages ?? [];
            if (documents.Any(document => document.IsEmpty) || passages.Any(string.IsNullOrWhiteSpace) || documents.Count + passages.Count == 0)
            {
                return Invalid($"cases[{at}]", "A case expects at least one document or passage, none of them empty.");
            }
        }

        return null;
    }

    private static List<EvaluationCase> Cases(EvaluationSetRequest request) =>
        [.. request.Cases.Select(evaluationCase => new EvaluationCase(evaluationCase.Question.Trim(), evaluationCase.Documents is { Count: > 0 } documents ? [.. documents.Distinct()] : null, evaluationCase.Passages is { Count: > 0 } passages ? [.. passages.Select(passage => passage.Trim())] : null))];

    private static ValidationError Invalid(string field, string message) => new([new(field, message)], EvaluationErrors.Invalid);

    private static EvaluationSetDto Dto(EvaluationSet set, int runs) => new(set.Id, set.DatasetId, set.Name, set.Cases, runs, set.CreatedAt, set.UpdatedAt);

    private static EvaluationRunDto Dto(EvaluationRun run) => new(run.Id, run.SetId, run.Settings, run.Metrics, run.Cases, run.RanAt)
    {
        Strategy = run.Strategy,
        Template = run.Template,
        Answers = run.Answers,
        Cost = run.Cost,
    };

    // A case answered whole, as the answer route gives it with stream off, with the tokens it reported.
    private static async Task<Result<(MeasuredAnswer Answer, long Tokens)>> AnswerAsync(IAnswerService answers, RetrievalRequest question, CancellationToken cancellationToken)
    {
        AnswerCompleted? completed = null;
        CitedAnswer? cited = null;
        long tokens = 0;
        await foreach (var item in answers.AnswerAsync(new AnswerRequest(question) { Stream = false }, cancellationToken).ConfigureAwait(false))
        {
            switch (item)
            {
                case AnswerFailed failed:
                    return failed.Error;
                case AnswerCitations citations:
                    cited = citations.Answer;
                    break;
                case AnswerUsage usage:
                    tokens += usage.InputTokens + usage.OutputTokens;
                    break;
                case AnswerCompleted done:
                    completed = done;
                    break;
            }
        }

        if (completed is null)
        {
            return Error.Unexpected(RetrievalErrors.Invalid, "The answer ended without a result.");
        }

        return (new MeasuredAnswer(cited?.Text ?? completed.Text, completed.Citations, cited?.Sources ?? completed.Sources, completed.FinishReason == "empty"), tokens);
    }

    private static SavedQueryDto Dto(SavedQuery query) => new(query.Id, query.DatasetId, query.Name, query.Question, query.Settings, query.CreatedAt);

    private async Task<EvaluationSet?> FindAsync(DatasetId dataset, Guid id, bool tracked, CancellationToken cancellationToken)
    {
        var sets = tracked ? context.EvaluationSets : context.EvaluationSets.AsNoTracking();
        return await sets.FirstOrDefaultAsync(set => set.Id == id && set.DatasetId == dataset, cancellationToken).ConfigureAwait(false);
    }

    private async Task<EvaluationRun?> RunOfAsync(DatasetId dataset, Guid id, Guid runId, CancellationToken cancellationToken) =>
        await FindAsync(dataset, id, tracked: false, cancellationToken).ConfigureAwait(false) is null
            ? null
            : await context.EvaluationRuns.AsNoTracking().FirstOrDefaultAsync(run => run.Id == runId && run.SetId == id, cancellationToken).ConfigureAwait(false);
}

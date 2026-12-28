namespace Prism.Studio.Operate.Evaluation;

/// <summary>A case's result as an evaluation run keeps it: passed, failed, not graded or an error, why, its cost and duration, and its run.</summary>
/// <param name="Case">The case.</param>
/// <param name="Key">The case's identifier within its set.</param>
/// <param name="Input">What the user said.</param>
/// <param name="Outcome">One of <see cref="CaseOutcomes"/>.</param>
/// <param name="Checks">The checks, in order.</param>
public sealed record CaseResult(Guid Case, string Key, string Input, string Outcome, IReadOnlyList<EvaluationCheck> Checks)
{
    /// <summary>The run's answer, at most 4,000 characters.</summary>
    public string? Output { get; init; }

    /// <summary>The case's run.</summary>
    public string? Run { get; init; }

    /// <summary>Its cost; null when not known.</summary>
    public decimal? Cost { get; init; }

    /// <summary>How long it took, in milliseconds.</summary>
    public int? DurationMs { get; init; }

    /// <summary>When the case finished.</summary>
    public DateTimeOffset FinishedAt { get; init; }

    /// <summary>Why the case did not pass, in a line: the first check that failed or could not be graded.</summary>
    public string? Note => Outcome == CaseOutcomes.Passed ? null : Checks.FirstOrDefault(c => c.Passed == false)?.Reason ?? Checks.FirstOrDefault(c => c.Passed is null)?.Reason;
}

/// <summary>A case to run, with its place in the set.</summary>
/// <param name="Id">The case.</param>
/// <param name="Form">The case in the component's form.</param>
public sealed record PlannedCase(Guid Id, EvaluationCaseForm Form);

/// <summary>
/// The run of a set's cases (T11.5; L11, section 3): at most <see cref="MaxConcurrency"/> cases at a time, each recorded as it finishes, so that a run
/// taken up again repeats none that finished; the cases still to start are started only while the run is not cancelled, and a cancellation stops
/// those in flight through their token.
/// </summary>
public static class EvaluationExecution
{
    /// <summary>The most cases of one workspace that run at once.</summary>
    public const int MaxConcurrency = 4;

    /// <summary>Runs every case that has not finished, <paramref name="degree"/> at a time; how many it ran. A case's result is recorded before the
    /// next case takes its place.</summary>
    /// <param name="cases">The set's cases, in order.</param>
    /// <param name="finished">The cases that finished before, in an earlier attempt.</param>
    /// <param name="run">Runs one case to its result.</param>
    /// <param name="record">Records one case's result.</param>
    /// <param name="cancelled">Whether the run was cancelled; asked before each case starts.</param>
    /// <param name="degree">How many cases run at once.</param>
    /// <param name="ct">Stops the cases in flight, as the host stops: the cases are left to a later attempt.</param>
    /// <param name="watchEvery">How often a cancellation is looked for while cases run; two seconds when null.</param>
    /// <param name="time">The clock of the watch.</param>
    public static async Task<int> RunAsync(IReadOnlyList<PlannedCase> cases, IReadOnlySet<Guid> finished, Func<PlannedCase, CancellationToken, Task<CaseResult>> run,
        Func<CaseResult, CancellationToken, Task> record, Func<CancellationToken, ValueTask<bool>> cancelled, int degree, CancellationToken ct,
        TimeSpan? watchEvery = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentNullException.ThrowIfNull(finished);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(cancelled);
        ArgumentOutOfRangeException.ThrowIfLessThan(degree, 1);
        var pending = cases.Where(c => !finished.Contains(c.Id)).ToList();
        var ran = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // A cancellation asked for while cases run stops those in flight, not only those still to start.
        var watching = Task.Run(async () =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(watchEvery ?? TimeSpan.FromSeconds(2), time ?? TimeProvider.System, stop.Token);
                    if (await cancelled(stop.Token))
                    {
                        await stop.CancelAsync();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The run ended or was stopped.
            }
        }, CancellationToken.None);
        try
        {
            await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = stop.Token }, async (item, token) =>
            {
                if (await cancelled(token))
                {
                    await stop.CancelAsync();
                    return;
                }

                var result = await run(item, token);
                await record(result, CancellationToken.None);
                Interlocked.Increment(ref ran);
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && stop.IsCancellationRequested)
        {
            // The run was cancelled: the cases still to start are not started, and those in flight were stopped through their token.
        }
        finally
        {
            await stop.CancelAsync();
            await watching;
        }

        return ran;
    }
}

/// <summary>A case of two runs of one set side by side (design 09, section 1.4).</summary>
/// <param name="Key">The case's identifier within its set.</param>
/// <param name="Input">What the user says.</param>
/// <param name="Change"><c>regressed</c>: passed and now does not; <c>fixed</c>: did not pass and now does; <c>unchanged</c>; <c>added</c>: only in the
/// later run; <c>removed</c>: only in the earlier.</param>
public sealed record ComparedCase(string Key, string Input, string Change)
{
    /// <summary>Whether it passed in the earlier run; null when the run did not have it.</summary>
    public bool? From { get; init; }

    /// <summary>Whether it passed in the later run; null when the run did not have it.</summary>
    public bool? To { get; init; }

    /// <summary>Its outcome in the earlier run.</summary>
    public string? FromOutcome { get; init; }

    /// <summary>Its outcome in the later run.</summary>
    public string? ToOutcome { get; init; }

    /// <summary>Its cost in the earlier run.</summary>
    public decimal? FromCost { get; init; }

    /// <summary>Its cost in the later run.</summary>
    public decimal? ToCost { get; init; }

    /// <summary>Its duration in the earlier run, in milliseconds.</summary>
    public int? FromDurationMs { get; init; }

    /// <summary>Its duration in the later run, in milliseconds.</summary>
    public int? ToDurationMs { get; init; }

    /// <summary>Why it did not pass in the later run.</summary>
    public string? Note { get; init; }
}

/// <summary>Compares two runs of one set case by case: a case that passed and now fails comes first, then those that now pass, then the cases only
/// one run has, then the unchanged; within each, in the set's order.</summary>
public static class EvaluationComparison
{
    /// <summary>The cases of two runs side by side.</summary>
    /// <param name="from">The earlier run's results.</param>
    /// <param name="to">The later run's results.</param>
    /// <param name="order">The set's cases' keys in order, which orders cases within a kind of change.</param>
    public static IReadOnlyList<ComparedCase> Compare(IReadOnlyList<CaseResult> from, IReadOnlyList<CaseResult> to, IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(order);
        var before = from.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var after = to.GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var keys = order.Concat(after.Keys).Concat(before.Keys).Distinct(StringComparer.Ordinal).Where(k => before.ContainsKey(k) || after.ContainsKey(k)).ToList();
        var rows = new List<(int Rank, int Place, ComparedCase Case)>();
        for (var place = 0; place < keys.Count; place++)
        {
            var key = keys[place];
            before.TryGetValue(key, out var a);
            after.TryGetValue(key, out var b);
            bool? passedBefore = a is null ? null : a.Outcome == CaseOutcomes.Passed;
            bool? passedAfter = b is null ? null : b.Outcome == CaseOutcomes.Passed;
            var (rank, change) = (passedBefore, passedAfter) switch
            {
                (true, false) => (0, "regressed"),
                (false, true) => (1, "fixed"),
                (null, _) => (2, "added"),
                (_, null) => (3, "removed"),
                _ => (4, "unchanged"),
            };
            rows.Add((rank, place, new ComparedCase(key, (b ?? a)!.Input, change)
            {
                From = passedBefore,
                To = passedAfter,
                FromOutcome = a?.Outcome,
                ToOutcome = b?.Outcome,
                FromCost = a?.Cost,
                ToCost = b?.Cost,
                FromDurationMs = a?.DurationMs,
                ToDurationMs = b?.DurationMs,
                Note = b?.Note,
            }));
        }

        return [.. rows.OrderBy(r => r.Rank).ThenBy(r => r.Place).Select(r => r.Case)];
    }
}

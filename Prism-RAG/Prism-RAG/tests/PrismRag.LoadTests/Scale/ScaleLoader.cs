using System.Globalization;
using PrismRag.Abstractions.Search;

namespace PrismRag.LoadTests.Scale;

/// <summary>What writing a corpus to a store took.</summary>
/// <param name="Records">The records the collection holds.</param>
/// <param name="Written">The records this run wrote; none when an earlier run's collection was reused.</param>
/// <param name="Elapsed">How long the writing took.</param>
public sealed record ScaleLoadResult(long Records, long Written, TimeSpan Elapsed)
{
    /// <summary>Records written a second.</summary>
    public double PerSecond => Written == 0 ? 0 : Written / Elapsed.TotalSeconds;
}

/// <summary>
/// Writes a scale corpus to a store's chunk collection through the search port, as the platform's indexer writes, with the
/// profile's writers each taking the next batch of chunk numbers: the generator writes each batch as it is taken, so the
/// run holds a few batches at a time whatever the corpus's size. Progress goes to <c>scale-progress.log</c> in the reports'
/// folder; the run stops when the system drive's free space falls below <see cref="ScaleGuard.MinimumFreeBytes"/>.
/// </summary>
public static class ScaleLoader
{
    /// <summary>
    /// Writes the corpus, or keeps a collection that holds it when the profile reuses. With <paramref name="keepCollection"/>
    /// the collection is written to as it is, which a run that wrote part of it before counting its objects asks for.
    /// </summary>
    public static async Task<ScaleLoadResult> LoadAsync(ScaleStore store, ScaleCorpus corpus, ScaleProfile profile, string progressFile, CancellationToken cancellationToken, bool keepCollection = false)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentNullException.ThrowIfNull(profile);
        var spec = ChunkCollection.Spec(corpus.Spec.Dimensions);
        var started = TimeProvider.System.GetTimestamp();
        if (profile.Reuse)
        {
            try
            {
                var stats = await store.Provider.GetStatsAsync(spec.Name, cancellationToken).ConfigureAwait(false);
                if (stats.RecordCount == corpus.Spec.Chunks)
                {
                    return new ScaleLoadResult(stats.RecordCount, 0, TimeSpan.Zero);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // No collection yet: write it.
            }
        }

        if (!keepCollection)
        {
            await store.Provider.DropCollectionAsync(spec.Name, cancellationToken).ConfigureAwait(false);
        }

        await store.Provider.EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
        var index = store.Provider.GetIndex(spec.Name);
        var total = corpus.Spec.Chunks;
        long next = 0, written = 0, reported = 0;
        Directory.CreateDirectory(Path.GetDirectoryName(progressFile)!);
        using var writing = new SemaphoreSlim(1, 1);
        var writers = Enumerable.Range(0, profile.LoadWriters).Select(_ => Task.Run(
            async () =>
            {
                while (true)
                {
                    var from = Interlocked.Add(ref next, profile.LoadBatch) - profile.LoadBatch;
                    if (from >= total)
                    {
                        return;
                    }

                    var to = Math.Min(total, from + profile.LoadBatch);
                    await index.UpsertAsync([.. corpus.Records(from, to)], cancellationToken).ConfigureAwait(false);
                    var done = Interlocked.Add(ref written, to - from);
                    var step = Math.Max(total / 50, profile.LoadBatch);
                    var mark = done / step;
                    if (mark > Interlocked.Read(ref reported) && Interlocked.Exchange(ref reported, mark) < mark)
                    {
                        ScaleGuard.RequireDiskSpace();
                        var elapsed = TimeProvider.System.GetElapsedTime(started);
                        var line = string.Create(CultureInfo.InvariantCulture, $"{TimeProvider.System.GetUtcNow():O} {store.Key} {done:N0}/{total:N0} in {elapsed.TotalSeconds:F0} s, {done / elapsed.TotalSeconds:F0}/s, C: {ScaleGuard.FreeBytes() / (1024.0 * 1024 * 1024):F1} GiB free\n");
                        await writing.WaitAsync(cancellationToken).ConfigureAwait(false);
                        try
                        {
                            await File.AppendAllTextAsync(progressFile, line, cancellationToken).ConfigureAwait(false);
                        }
                        finally
                        {
                            writing.Release();
                        }
                    }
                }
            },
            cancellationToken)).ToList();
        await Task.WhenAll(writers).ConfigureAwait(false);
        return new ScaleLoadResult(total, written, TimeProvider.System.GetElapsedTime(started));
    }
}

/// <summary>The run's guard on the machine's resources.</summary>
public static class ScaleGuard
{
    /// <summary>The free space on the system drive below which a run stops: 20 GiB.</summary>
    public const long MinimumFreeBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>The free bytes of the drive the system's temporary folder is on, where Docker keeps its disk on a workstation.</summary>
    public static long FreeBytes() => new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!).AvailableFreeSpace;

    /// <summary>Stops the run when free space falls below the minimum.</summary>
    /// <exception cref="InvalidOperationException">Free space is below the minimum.</exception>
    public static void RequireDiskSpace()
    {
        var free = FreeBytes();
        if (free < MinimumFreeBytes)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The run stops: {free / (1024.0 * 1024 * 1024):F1} GiB free on the system drive, under the 20 GiB it keeps."));
        }
    }
}

/// <summary>The search the platform's recall step sends for a question (design 06 §6; NFR-PERF-001: 64 candidates, no reranker).</summary>
public static class ScaleSearch
{
    /// <summary>
    /// Both legs in one request, as every store of the scale run fuses on the server: the keyword leg over the keyword,
    /// question, title and text fields with the analyser's default boosts (main terms 5; fields 30, 20, 2 and 2) and 30 % of the terms to match, the dense leg with the
    /// default floor, 1,024 candidates a leg (the pipeline's defaults), a weighted sum of 0.7 and 0.3, and 64 candidates
    /// returned with every field, as the recall step asks for them.
    /// </summary>
    public static SearchRequest Request(ScaleQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return new SearchRequest(question.Scope)
        {
            Lexical = new LexicalQuery
            {
                Terms = [.. question.Terms.Select(term => new WeightedTerm(term, 5))],
                Fields = [new FieldBoost(IndexFields.Keywords, 30), new FieldBoost(IndexFields.Questions, 20), new FieldBoost(IndexFields.Title, 2), new FieldBoost(IndexFields.Text, 2)],
                MinimumShouldMatch = 0.3,
                RawText = question.Text,
                K = 1_024,
            },
            Dense = new DenseQuery(question.Vector, 1_024, MinimumSimilarity: 0.1),
            Fusion = FusionSpec.WeightedSum(0.7, 0.3),
            Fields = FieldSelection.All,
            Limit = 64,
        };
    }
}

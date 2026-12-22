using System.Diagnostics;
using System.Globalization;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>
/// NFR-PERF-001 at MVP scale: a hybrid query over 100,000 records of 384 dimensions in one workspace answers within
/// 400 ms at the 95th percentile. The tier <c>Perf</c> runs with the benchmarks (WP-9.9), not with every build.
/// </summary>
[Trait("Category", "Perf")]
public sealed class SearchPerformanceTests
{
    private const int Records = 100_000;
    private const int Dimensions = 384;
    private const int Queries = 60;

    private static readonly string[] _words =
    [
        "solar", "wind", "grid", "storage", "battery", "turbine", "panel", "inverter", "tariff", "demand", "supply", "carbon",
        "hydrogen", "nuclear", "coal", "gas", "price", "forecast", "capacity", "network", "outage", "load", "peak", "heat",
    ];

    [Fact]
    public async Task A_hybrid_query_over_100_000_records__answers_within_400_ms_at_the_95th_percentile()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var provider = new Disposing(await SearchServer.CreateAsync(cancellation, configure: options => options.Partitions = 8));
        var spec = ChunkCollection.Spec(Dimensions);
        await provider.Store.EnsureCollectionAsync(spec, cancellation);
        var index = provider.Store.GetIndex(spec.Name);
        var scope = new IndexScope(WorkspaceId.New(), DatasetId.New());
        var document = DocumentId.New();

        foreach (var batch in Enumerable.Range(0, Records).Chunk(5_000))
        {
            await index.UpsertAsync([.. batch.Select(number => Record(scope, document, number))], cancellation);
        }

        var timings = new List<double>();
        for (var query = 0; query < Queries; query++)
        {
            var request = new SearchRequest(scope)
            {
                Lexical = new LexicalQuery { Terms = [new WeightedTerm(_words[query % _words.Length]), new WeightedTerm(_words[(query * 7) % _words.Length])] },
                Dense = new DenseQuery(Vector(1_000_000 + query), K: 64),
                Limit = 10,
            };
            var watch = Stopwatch.StartNew();
            var response = await index.SearchAsync(request, cancellation);
            watch.Stop();
            response.Hits.Should().NotBeEmpty();
            if (query >= 10)
            {
                timings.Add(watch.Elapsed.TotalMilliseconds);
            }
        }

        timings.Sort();
        var p95 = timings[(int)Math.Ceiling(timings.Count * 0.95) - 1];
        var report = string.Create(CultureInfo.InvariantCulture, $"Hybrid query over {Records} records: p50 {timings[timings.Count / 2]:F1} ms, p95 {p95:F1} ms.");
        TestContext.Current.TestOutputHelper?.WriteLine(report);
        await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "search-performance.txt"), report, cancellation);
        p95.Should().BeLessThanOrEqualTo(400);
    }

    private static IndexRecord Record(IndexScope scope, DocumentId document, int number) => new()
    {
        Id = $"p{number:D6}",
        Workspace = scope.Workspace,
        Dataset = scope.Datasets[0],
        Document = document,
        Generation = 1,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = "chunk",
            [IndexFields.Ordinal] = number,
            [IndexFields.Text] = string.Join(' ', Enumerable.Range(0, 40).Select(position => _words[Mix(number, position) % _words.Length])),
            [IndexFields.Title] = $"Report {number % 500}",
            [IndexFields.Available] = true,
            [IndexFields.Language] = "en",
        },
        Vector = Vector(number),
    };

    /// <summary>A unit vector spread over the dimensions by a hash of the seed: deterministic, and no two alike.</summary>
    private static float[] Vector(int seed)
    {
        var vector = new float[Dimensions];
        for (var index = 0; index < Dimensions; index++)
        {
            vector[index] = (Mix(seed, index) % 2001 / 1000f) - 1f;
        }

        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        return [.. vector.Select(value => value / norm)];
    }

    private static int Mix(int seed, int position)
    {
        var hash = unchecked((uint)((seed * 73_856_093) ^ (position * 19_349_663)));
        hash ^= hash >> 13;
        hash = unchecked(hash * 0x5bd1e995);
        hash ^= hash >> 15;
        return (int)(hash & 0x7fffffff);
    }
}

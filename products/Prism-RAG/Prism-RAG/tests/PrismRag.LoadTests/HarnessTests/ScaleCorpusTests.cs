using PrismRag.Abstractions.Search;
using PrismRag.LoadTests.Scale;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class ScaleCorpusTests
{
    private static readonly ScaleCorpusSpec _spec = ScaleCorpusSpec.Full.Scaled(40_000, workspaces: 500) with { Dimensions = 256, Topics = 512 };

    [Fact]
    public void The_same_seed__writes_the_same_records()
    {
        var first = new ScaleCorpus(_spec).Record(12_345);
        var second = new ScaleCorpus(_spec).Record(12_345);

        second.Id.Should().Be(first.Id);
        second.Workspace.Should().Be(first.Workspace);
        second.Dataset.Should().Be(first.Dataset);
        second.Document.Should().Be(first.Document);
        second.Fields[IndexFields.Text].Should().Be(first.Fields[IndexFields.Text]);
        second.Vector.ToArray().Should().Equal(first.Vector.ToArray());
    }

    [Fact]
    public void Another_seed__writes_another_corpus()
    {
        var first = new ScaleCorpus(_spec).Record(7);
        var other = new ScaleCorpus(_spec with { Seed = _spec.Seed + 1 }).Record(7);

        other.Workspace.Should().NotBe(first.Workspace);
        other.Vector.ToArray().Should().NotEqual(first.Vector.ToArray());
    }

    [Fact]
    public void A_record__is_a_chunk_of_the_collection_with_a_unit_vector_of_its_width()
    {
        var corpus = new ScaleCorpus(_spec);
        var record = corpus.Record(101);

        record.Vector.Length.Should().Be(_spec.Dimensions);
        ClusteredVectors.Cosine(record.Vector.Span, record.Vector.Span).Should().BeApproximately(1, 1e-4);
        record.Fields[IndexFields.Kind].Should().Be("chunk");
        record.Fields[IndexFields.Available].Should().Be(true);
        record.Fields[IndexFields.Ordinal].Should().Be(101 % _spec.ChunksPerDocument);
        ((string)record.Fields[IndexFields.Text]!).Should().Contain(corpus.Code(101 / _spec.ChunksPerDocument));
        corpus.Population.Datasets(corpus.WorkspaceOfChunk(101)).Should().Contain(record.Dataset);
        ChunkCollection.Spec(_spec.Dimensions).Fields.Select(field => field.Name).Should().Contain(record.Fields.Keys);
    }

    [Fact]
    public void Records__are_written_one_range_at_a_time()
    {
        var corpus = new ScaleCorpus(_spec);

        var records = corpus.Records(100, 140).ToList();

        records.Select(record => record.Id).Should().Equal(Enumerable.Range(100, 40).Select(number => ScaleCorpus.RecordId(number)));
    }

    [Fact]
    public void Vectors__cluster_by_document_and_topic__not_evenly_over_the_sphere()
    {
        var corpus = new ScaleCorpus(_spec with { Dimensions = 1_024, Topics = 4_096 });
        var size = _spec.ChunksPerDocument;
        float[] Vector(long chunk) => corpus.Record(chunk).Vector.ToArray();

        // Two chunks of one document; two documents of one topic; documents of different topics.
        var sameDocument = Enumerable.Range(0, 20).Average(document => ClusteredVectors.Cosine(Vector(document * size), Vector((document * size) + 1)));
        var pairs = FindPairs(corpus, 20);
        var sameTopic = pairs.Same.Average(pair => ClusteredVectors.Cosine(Vector(pair.First * size), Vector(pair.Second * size)));
        var otherTopic = pairs.Other.Average(pair => ClusteredVectors.Cosine(Vector(pair.First * size), Vector(pair.Second * size)));

        sameDocument.Should().BeInRange(0.65, 0.80);
        sameTopic.Should().BeInRange(0.50, 0.66);
        otherTopic.Should().BeInRange(0.08, 0.22, "an embedding space leans one way: unrelated texts are not orthogonal");
    }

    [Fact]
    public void A_question__is_nearest_the_chunk_it_was_drawn_from_and_names_its_document()
    {
        var corpus = new ScaleCorpus(_spec);
        var question = corpus.Questions(1).Single();
        var chunk = long.Parse(question.Chunk[2..], System.Globalization.CultureInfo.InvariantCulture);
        var source = corpus.Record(chunk);
        var neighbour = corpus.Record(chunk % _spec.ChunksPerDocument == 0 ? chunk + 1 : chunk - 1);

        question.Scope.Workspace.Should().Be(source.Workspace);
        question.Terms[0].Should().Be(corpus.Code(chunk / _spec.ChunksPerDocument));
        question.Text.Should().Contain(question.Terms[1]).And.Contain(question.Terms[2]);
        ClusteredVectors.Cosine(question.Vector.Span, source.Vector.Span).Should().BeGreaterThan(ClusteredVectors.Cosine(question.Vector.Span, neighbour.Vector.Span));
        ClusteredVectors.Cosine(question.Vector.Span, source.Vector.Span).Should().BeGreaterThan(0.85);
    }

    [Fact]
    public void A_spec_with_fewer_documents_than_workspaces__is_refused()
    {
        var act = () => new TenantPopulation(ScaleCorpusSpec.Full.Scaled(1_000, workspaces: 100));

        act.Should().Throw<ArgumentException>().WithMessage("*fewer than the 100 workspaces*");
    }

    [Theory]
    [InlineData(100_000_000, "100m")]
    [InlineData(1_000_000, "1m")]
    [InlineData(250_000, "250k")]
    [InlineData(1_234, "1234")]
    public void A_scaled_corpus__is_named_by_its_size(long chunks, string label)
    {
        ScaleCorpusSpec.Full.Scaled(chunks).Name.Should().Be("scale-" + label);
    }

    private static (List<(long First, long Second)> Same, List<(long First, long Second)> Other) FindPairs(ScaleCorpus corpus, int count)
    {
        var same = new List<(long, long)>();
        var other = new List<(long, long)>();
        for (long document = 0; document + 1 < corpus.Spec.Documents && (same.Count < count || other.Count < count); document++)
        {
            var workspace = corpus.Population.WorkspaceOf(document);
            for (var next = document + 1; next < Math.Min(corpus.Spec.Documents, document + 400); next++)
            {
                if (corpus.Population.WorkspaceOf(next) != workspace)
                {
                    continue;
                }

                var alike = corpus.Vectors.TopicOf(workspace, document) == corpus.Vectors.TopicOf(workspace, next);
                if (alike && same.Count < count)
                {
                    same.Add((document, next));
                    break;
                }

                if (!alike && other.Count < count)
                {
                    other.Add((document, next));
                    break;
                }
            }
        }

        return (same, other);
    }
}

[Trait("Category", "Unit")]
public sealed class TenantPopulationTests
{
    [Fact]
    public void Ten_thousand_workspaces__have_ids_datasets_and_at_least_a_document_each()
    {
        var spec = ScaleCorpusSpec.Full.Scaled(1_000_000);
        var population = new TenantPopulation(spec);

        var sizes = population.ChunksPerWorkspace();

        population.Count.Should().Be(10_000);
        Enumerable.Range(0, population.Count).Select(population.Workspace).Should().OnlyHaveUniqueItems();
        Enumerable.Range(0, population.Count).Should().OnlyContain(index => population.Datasets(index).Count >= 1 && population.Datasets(index).Count <= 3);
        sizes.Sum().Should().Be(spec.Chunks);
        sizes.Min().Should().BeGreaterThanOrEqualTo(spec.ChunksPerDocument);
    }

    [Fact]
    public void Sizes__follow_zipfs_law_with_a_long_tail()
    {
        var spec = ScaleCorpusSpec.Full.Scaled(10_000_000);
        var sizes = new TenantPopulation(spec).ChunksPerWorkspace();
        var ordered = sizes.OrderDescending().ToList();

        // About a tenth of the corpus in the largest of 10,000 (1 / H(10,000) is 0.102), the median a small fraction of it.
        ((double)sizes[0] / spec.Chunks).Should().BeInRange(0.09, 0.11);
        ordered[0].Should().Be(sizes[0]);
        ((double)ordered[ordered.Count / 2] / ordered[0]).Should().BeLessThan(0.01);
        ((double)ordered.Take(100).Sum() / spec.Chunks).Should().BeGreaterThan(0.5, "a hundred tenants hold most of the data");
    }

    [Fact]
    public void Every_prefix_of_the_documents__is_spread_over_the_workspaces_as_the_whole_is()
    {
        var spec = ScaleCorpusSpec.Full.Scaled(2_000_000, workspaces: 1_000);
        var population = new TenantPopulation(spec);
        var first = new long[spec.Workspaces];
        for (long document = spec.Workspaces; document < spec.Workspaces + 20_000; document++)
        {
            first[population.WorkspaceOf(document)]++;
        }

        // The largest workspace's share of the first 20,000 documents after the seeds is its share of the corpus.
        var share = 1 / Enumerable.Range(1, spec.Workspaces).Sum(rank => 1.0 / rank);
        ((double)first[0] / 20_000).Should().BeApproximately(share, 0.005);
    }

    [Fact]
    public void A_documents_dataset__is_one_of_its_workspaces()
    {
        var population = new TenantPopulation(ScaleCorpusSpec.Full.Scaled(200_000, workspaces: 300));

        Enumerable.Range(0, 2_000).Should().OnlyContain(document => population.Datasets(population.WorkspaceOf(document)).Contains(population.DatasetOf(document)));
    }
}

[Trait("Category", "Unit")]
public sealed class ScaleProfileTests
{
    [Fact]
    public void The_full_profile__is_the_plans_scale()
    {
        ScaleProfile.Full.Search.Chunks.Should().Be(100_000_000);
        ScaleProfile.Full.Search.Dimensions.Should().Be(1_024);
        ScaleProfile.Full.Search.Workspaces.Should().Be(10_000);
        ScaleProfile.Full.Tenancy.Workspaces.Should().Be(10_000);
        ScaleProfile.Full.RelationalWorkspaces.Should().Be(10_000);
        ScaleProfile.Full.IngestionWorkers.Should().Be((1, 16));
        ScaleProfile.Full.Stores.Should().BeEquivalentTo(["qdrant", "elasticsearch", "opensearch"]);
    }

    [Theory]
    [InlineData(null, "smoke")]
    [InlineData("local", "local")]
    [InlineData(" FULL ", "full")]
    public void A_name__selects_a_profile(string? name, string expected)
    {
        ScaleProfile.Named(name).Name.Should().Be(expected);
    }

    [Fact]
    public void An_unknown_name__is_refused()
    {
        var act = () => ScaleProfile.Named("huge");

        act.Should().Throw<ArgumentException>().WithMessage("*smoke, local or full*");
    }

    [Fact]
    public void Variables__change_the_sizes_stores_and_settings()
    {
        var variables = new Dictionary<string, string>
        {
            ["PRISM_RAG_SCALE_CHUNKS"] = "5_000_000",
            ["PRISM_RAG_SCALE_WORKSPACES"] = "2000",
            ["PRISM_RAG_SCALE_STORES"] = "Qdrant, opensearch",
            ["PRISM_RAG_SCALE_SETTINGS"] = "HnswM=24; Shards=4",
            ["PRISM_RAG_SCALE_REUSE"] = "1",
            ["PRISM_RAG_SCALE_MEMORY_GB"] = "12",
        };

        var profile = ScaleProfile.Local.With(variables.GetValueOrDefault);

        profile.Search.Chunks.Should().Be(5_000_000);
        profile.Search.Workspaces.Should().Be(2_000);
        profile.Tenancy.Workspaces.Should().Be(2_000);
        profile.Tenancy.Chunks.Should().Be(ScaleProfile.Local.Tenancy.Chunks);
        profile.Stores.Should().Equal("qdrant", "opensearch");
        profile.StoreSettings.Should().BeEquivalentTo(new Dictionary<string, string> { ["HnswM"] = "24", ["Shards"] = "4" });
        profile.Reuse.Should().BeTrue();
        profile.StoreMemoryGiB.Should().Be(12);
    }

    [Theory]
    [InlineData("PRISM_RAG_SCALE_STORES", "mongo")]
    [InlineData("PRISM_RAG_SCALE_CHUNKS", "lots")]
    [InlineData("PRISM_RAG_SCALE_SETTINGS", "HnswM")]
    public void A_variable_that_cannot_be_read__is_refused(string variable, string value)
    {
        var act = () => ScaleProfile.Smoke.With(name => name == variable ? value : null);

        act.Should().Throw<ArgumentException>().WithMessage($"*{variable}*");
    }

    [Fact]
    public void A_report__goes_beside_the_load_runs_and_reports_the_gates_named()
    {
        var report = ScaleProfile.Local.Report("scale-search-qdrant", Harness.Gates.IngestionScaledOut);

        report.Profile.Name.Should().Be("scale-local");
        report.Profile.Enforces(Harness.Gates.ScaleRetrievalP95).Should().BeTrue();
        report.Profile.Enforces(Harness.Gates.IngestionScaledOut).Should().BeFalse();
    }
}

[Trait("Category", "Unit")]
public sealed class AutoscalePolicyTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(20, 1)]
    [InlineData(21, 2)]
    [InlineData(160, 8)]
    [InlineData(10_000, 16)]
    public void The_workers_wanted__are_the_jobs_over_the_target_rounded_up_within_the_bounds(long jobs, int workers)
    {
        new AutoscalePolicy(1, 16, 20, TimeSpan.FromMinutes(5)).Desired(jobs).Should().Be(workers);
    }

    [Fact]
    public void Workers__are_added_at_once_and_removed_only_after_the_queue_asked_for_fewer_through_the_window()
    {
        var time = new ManualTime();
        var autoscaler = new QueueAutoscaler(new AutoscalePolicy(1, 8, 10, TimeSpan.FromSeconds(30)), time);

        autoscaler.Next(1, 75).Should().Be(8, "75 jobs want eight workers at once");
        time.Advance(TimeSpan.FromSeconds(10));
        autoscaler.Next(8, 5).Should().Be(8, "the window still holds the eight asked for");
        time.Advance(TimeSpan.FromSeconds(15));
        autoscaler.Next(8, 25).Should().Be(8);
        time.Advance(TimeSpan.FromSeconds(31));
        autoscaler.Next(8, 25).Should().Be(3, "the window holds only the three 25 jobs ask for");
        time.Advance(TimeSpan.FromSeconds(31));
        autoscaler.Next(3, 0).Should().Be(1);
    }

    // A clock that moves only when told to.
    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}

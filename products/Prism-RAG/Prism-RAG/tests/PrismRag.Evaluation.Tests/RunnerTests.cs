using System.Text.Json;

namespace PrismRag.Evaluation.Tests;

/// <summary>A folder of its own under the temporary folder, removed afterwards.</summary>
internal sealed class TemporaryFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("prismrag-eval-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose() => Directory.Delete(Path, recursive: true);
}

/// <summary>The MVP corpus as the generator writes it, and a corpus and suite read back.</summary>
[Trait("Category", "Unit")]
public sealed class CorpusTests
{
    [Fact]
    public void The_generator__writes_80_documents_in_the_P0_formats__and_the_three_question_sets()
    {
        using var folder = new TemporaryFolder();

        CorpusGenerator.Write(folder.Path);
        var corpus = Corpus.Load(new EvaluationSuite("full", folder.Path));

        corpus.Documents.Should().HaveCount(80);
        corpus.Documents.GroupBy(path => System.IO.Path.GetExtension(path) ?? string.Empty).ToDictionary(group => group.Key, group => group.Count())
            .Should().BeEquivalentTo(new Dictionary<string, int> { [".xlsx"] = 10, [".csv"] = 10, [".docx"] = 10, [".pdf"] = 10, [".md"] = 20, [".html"] = 10, [".txt"] = 10 });
        corpus.Retrieval.Should().HaveCount(80);
        corpus.Answers.Should().HaveCount(40);
        corpus.Unanswerable.Should().HaveCount(20);
        corpus.Retrieval.Should().OnlyContain(item => item.Documents.All(document => corpus.Documents.Any(path => System.IO.Path.GetFileName(path) == document)));
        corpus.Retrieval.Take(4).Select(item => item.Id).Should().Equal("r01a", "r01b", "r01c", "r01d");
        File.ReadAllText(corpus.Documents.Single(path => path.EndsWith("calder-smart-thermostat-warranty.md", StringComparison.Ordinal)))
            .Should().Contain(corpus.Retrieval.Single(item => item.Id == "r03c").Passages[0]);
    }

    [Fact]
    public void A_suite__selects_the_first_cases_of_each_set__and_the_hash_follows_the_documents()
    {
        using var folder = new TemporaryFolder();
        CorpusGenerator.Write(folder.Path);
        File.WriteAllText(folder.File("mvp.json"), """{ "name": "mvp", "corpus": ".", "k": 5, "select": { "retrieval": 4, "answers": 2, "unanswerable": 1 } }""");

        var suite = EvaluationSuite.Load(folder.File("mvp.json"));
        var corpus = Corpus.Load(suite);
        var hash = corpus.Hash();
        File.AppendAllText(corpus.Documents[0], "\nA change.");

        suite.Corpus.Should().Be(System.IO.Path.GetFullPath(folder.Path));
        suite.K.Should().Be(5);
        (corpus.Retrieval.Count, corpus.Answers.Count, corpus.Unanswerable.Count).Should().Be((4, 2, 1));
        Corpus.Load(suite).Hash().Should().NotBe(hash);
        hash.Should().HaveLength(64);
    }

    [Fact]
    public void A_suite_without_a_name_or_with_no_k__is_refused()
    {
        using var folder = new TemporaryFolder();
        File.WriteAllText(folder.File("bad.json"), """{ "name": "", "corpus": "." }""");
        File.WriteAllText(folder.File("zero.json"), """{ "name": "x", "corpus": ".", "k": 0 }""");

        FluentActions.Invoking(() => EvaluationSuite.Load(folder.File("bad.json"))).Should().Throw<InvalidDataException>();
        FluentActions.Invoking(() => EvaluationSuite.Load(folder.File("zero.json"))).Should().Throw<InvalidDataException>();
    }
}

/// <summary>Reports, baselines and what the <c>run</c> command says about them.</summary>
[Trait("Category", "Unit")]
public sealed class ReportTests
{
    private static EvaluationReport Report(double recall = 0.9) => EvaluationReport.Of("mvp", "offline", "lexical", new string('a', 64), 10,
    [
        new CaseResult("r1", "retrieval", "Where <b>?", new Dictionary<string, double> { ["recall@10"] = recall, ["mrr"] = 1 }, "1. a.md"),
        new CaseResult("r2", "retrieval", "q", new Dictionary<string, double> { ["recall@10"] = recall, ["mrr"] = 0 }, "1. b.md"),
        new CaseResult("a1", "answer", "q", new Dictionary<string, double> { ["groundedness"] = 0.5 }, "An answer."),
    ]);

    [Fact]
    public void A_report__averages_each_metric_over_its_cases__with_the_targets_it_has()
    {
        var report = Report();

        report.Metrics.Should().Equal(new Dictionary<string, double> { ["groundedness"] = 0.5, ["mrr"] = 0.5, ["recall@10"] = 0.9 });
        report.Targets.Should().Equal(new Dictionary<string, double> { ["recall@10"] = 0.85, ["groundedness"] = 0.85 });
        report.BelowTarget.Should().Equal("groundedness");
    }

    [Fact]
    public void A_report__is_written_as_JSON_and_as_an_encoded_page()
    {
        using var folder = new TemporaryFolder();
        var report = Report();

        var (json, html) = report.Write(folder.Path, BaselineComparer.Compare(SuiteBaseline.Of(Report(0.95)), report));

        JsonElement.Parse(File.ReadAllText(json)).GetProperty("metrics").GetProperty("recall@10").GetDouble().Should().Be(0.9);
        var page = File.ReadAllText(html);
        page.Should().Contain("Where &lt;b&gt;?").And.NotContain("<b>?");
        page.Should().Contain("<tr class=\"fail\"><td>recall@10</td><td>0.9000</td><td>0.8500</td><td>0.9500</td>");
    }

    [Fact]
    public void Baselines__round_trip__and_one_suite_is_replaced_without_the_others()
    {
        using var folder = new TemporaryFolder();
        var path = folder.File("nested/baseline.json");
        BaselineFile.Load(path).Suites.Should().BeEmpty();

        new BaselineFile(new Dictionary<string, SuiteBaseline>()).With("full", SuiteBaseline.Of(Report(0.8))).With("mvp", SuiteBaseline.Of(Report())).Save(path);
        var loaded = BaselineFile.Load(path);

        loaded.Suites.Keys.Should().BeEquivalentTo("full", "mvp");
        loaded.Suites["mvp"].Cases["r1"]["recall@10"].Should().Be(0.9);
        loaded.Suites["full"].Metrics["recall@10"].Should().Be(0.8);
    }

    [Fact]
    public void The_command__passes_without_a_baseline__writes_one_when_asked__and_then_fails_a_regression()
    {
        using var folder = new TemporaryFolder();
        var options = new RunOptions("suite.json", EvaluationMode.Offline, folder.File("recordings"), folder.File("baseline.json"), folder.File("reports"), UpdateBaseline: false);
        using var first = new StringWriter();
        using var update = new StringWriter();
        using var regressed = new StringWriter();
        using var improved = new StringWriter();

        EvaluationCommand.Report(Report(), options, first).Should().BeTrue();
        EvaluationCommand.Report(Report(), options with { UpdateBaseline = true }, update).Should().BeTrue();
        EvaluationCommand.Report(Report(0.8), options, regressed).Should().BeFalse();
        EvaluationCommand.Report(Report(0.95), options, improved).Should().BeTrue();

        first.ToString().Should().Contain("has no baseline for mvp").And.Contain("Below its target: groundedness.");
        update.ToString().Should().Contain("is now this run's");
        regressed.ToString().Should().Contain("Regression: recall@10 fell from 0.9000 to 0.8000.").And.Contain("case r1: recall@10").And.Contain("The quality gate failed");
        improved.ToString().Should().Contain("Improvement: recall@10 rose").And.Contain("The quality gate passed.");
    }

    [Fact]
    public void A_report_without_a_metric_the_baseline_has__fails_and_says_which()
    {
        using var folder = new TemporaryFolder();
        var options = new RunOptions("suite.json", EvaluationMode.Offline, folder.File("recordings"), folder.File("baseline.json"), folder.File("reports"), UpdateBaseline: false);
        var baseline = new SuiteBaseline(new Dictionary<string, double> { ["ndcg@10"] = 0.8 }, new Dictionary<string, IReadOnlyDictionary<string, double>>());
        new BaselineFile(new Dictionary<string, SuiteBaseline> { ["mvp"] = baseline }).Save(options.Baseline);
        using var output = new StringWriter();

        EvaluationCommand.Report(Report(), options, output).Should().BeFalse();
        output.ToString().Should().Contain("Missing: the run has no ndcg@10");
    }

    [Fact]
    public void The_options__default_to_the_MVP_suite_offline__and_refuse_an_unknown_mode()
    {
        var defaults = EvaluationCommand.Parse(["run"]);
        var replay = EvaluationCommand.Parse(["run", "--suite", "s.json", "--mode", "Replay", "--recordings", "r", "--baseline", "b.json", "--reports", "out", "--update-baseline"]);

        defaults.Mode.Should().Be(EvaluationMode.Offline);
        defaults.Suite.Should().EndWith(Path.Combine("tests", "eval", "suites", "mvp.json"));
        defaults.UpdateBaseline.Should().BeFalse();
        replay.Should().Be(new RunOptions(Path.GetFullPath("s.json"), EvaluationMode.Replay, Path.GetFullPath("r"), Path.GetFullPath("b.json"), Path.GetFullPath("out"), true));
        FluentActions.Invoking(() => EvaluationCommand.Parse(["run", "--mode", "live"])).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_replay_without_a_recording__is_refused__and_the_offline_session_needs_none()
    {
        using var folder = new TemporaryFolder();
        var recording = new Recording(folder.File("none"));

        FluentActions.Invoking(() => EvaluationSession.Create(EvaluationMode.Replay, recording)).Should().Throw<FileNotFoundException>();
        using var offline = EvaluationSession.Create(EvaluationMode.Offline, recording);
        offline.Judge.Name.Should().Be("lexical");
        offline.ModeName.Should().Be("offline");
        offline.Save();
        Directory.Exists(recording.Folder).Should().BeFalse("an offline run records nothing");
        EvaluationProvider.FromEnvironment().Should().BeNull("the tests name no endpoint");
    }
}

/// <summary>Two runs of one suite under two strategies, compared case by case with cost (C5.9, <c>EvaluationComparisonTests</c>).</summary>
[Trait("Category", "Unit")]
public sealed class EvaluationComparisonTests
{
    private static EvaluationReport Report(string strategy, double recall, double tokens) => EvaluationReport.Of("mvp", "offline", "lexical", new string('a', 64), 10,
    [
        new CaseResult("r1", "retrieval", "q", new Dictionary<string, double> { ["recall@10"] = recall }, "1. a.md"),
        new CaseResult("r2", "retrieval", "q", new Dictionary<string, double> { ["recall@10"] = 1 }, "1. b.md"),
    ]) with
    { Strategy = strategy, Cost = new Dictionary<string, double> { ["cost.answer_tokens"] = tokens } };

    [Fact]
    public void Two_strategies__are_compared_by_metric__by_case__and_by_cost()
    {
        var comparison = EvaluationComparison.Of(Report("hybrid", 0.5, 100), Report("corrective", 1, 340));

        (comparison.First, comparison.Second).Should().Be(("hybrid", "corrective"));
        comparison.Metrics.Single(metric => metric.Metric == "recall@10").Delta.Should().Be(0.25);
        comparison.Cases["r1"].Single().Delta.Should().Be(0.5);
        comparison.Cases["r2"].Single().Delta.Should().Be(0);
        comparison.Cost.Single().Delta.Should().Be(240);
        comparison.Lines().Should().Contain(line => line.Contains("case r1", StringComparison.Ordinal)).And.NotContain(line => line.Contains("case r2", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_strategy__has_its_own_section_of_the_baseline__and_runs_of_different_corpora_are_not_compared()
    {
        Report("hybrid", 1, 0).BaselineKey.Should().Be("mvp");
        Report("graph", 1, 0).BaselineKey.Should().Be("mvp@graph");
        var other = Report("graph", 1, 0) with { CorpusHash = new string('b', 64) };

        var act = () => EvaluationComparison.Of(Report("hybrid", 1, 0), other);

        act.Should().Throw<ArgumentException>();
    }
}

/// <summary>Whole runs on the API host with PostgreSQL in a container, on a corpus of three documents.</summary>
[Trait("Category", "Component")]
public sealed class EvaluationRunnerTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();

    public EvaluationRunnerTests()
    {
        var documents = Path.Combine(_folder.Path, "corpus", Corpus.DocumentsFolder);
        Directory.CreateDirectory(documents);
        File.WriteAllText(Path.Combine(documents, "leave.md"), "# Leave\n\nStaff get twenty-five days of annual leave each year.\n");
        File.WriteAllText(Path.Combine(documents, "travel.txt"), "Travel\n\nTrain tickets are booked through the travel desk.\n");
        File.WriteAllText(Path.Combine(documents, "parking.html"), "<html><body><h1>Parking</h1><p>Visitors park in the north car park.</p></body></html>");
        File.WriteAllText(Path.Combine(_folder.Path, "corpus", "retrieval.jsonl"), """{"id":"r1","question":"How many days of annual leave do staff get?","documents":["leave.md"],"passages":["Staff get twenty-five days of annual leave each year."]}""" + "\n");
        File.WriteAllText(Path.Combine(_folder.Path, "corpus", "answers.jsonl"), """{"id":"a1","question":"Where are train tickets booked?","reference":"Through the travel desk.","documents":["travel.txt"]}""" + "\n");
        File.WriteAllText(Path.Combine(_folder.Path, "corpus", "unanswerable.jsonl"), """{"id":"u1","question":"Which orchestra plays at the summer gala?"}""" + "\n");
        File.WriteAllText(_folder.File("three.json"), """{ "name": "three", "corpus": "corpus", "k": 5 }""");
    }

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static void ExpectScores(EvaluationReport report)
    {
        report.Cases.Select(result => result.Id).Should().Equal("r1", "a1", "u1");
        report.Metrics["recall@5"].Should().Be(1);
        report.Metrics["mrr"].Should().Be(1);
        report.Metrics["groundedness"].Should().Be(1);
        report.Metrics["citation-precision"].Should().Be(1);
        report.Metrics["unanswerable"].Should().Be(1);
        report.Cases[1].Detail.Should().Be("Train tickets are booked through the travel desk.");
    }

    [Fact]
    public async Task A_three_case_suite_runs_end_to_end__the_corpus_is_reused_while_its_hash_matches__and_the_reports_are_written()
    {
        var suite = EvaluationSuite.Load(_folder.File("three.json"));
        var corpus = Corpus.Load(suite);
        using var session = EvaluationSession.Create(EvaluationMode.Offline, new Recording(_folder.File("recordings")));
        await using var host = await EvaluationHost.StartAsync(session.Models, session.Provider, Cancellation);
        var runner = new EvaluationRunner(new ApiEvaluationTarget(host.Client, TimeProvider.System), session.Judge, session.ModeName);

        var first = await runner.RunAsync(suite, corpus, Cancellation);
        var second = await runner.RunAsync(suite, corpus, Cancellation);
        var (json, html) = second.Report.Write(_folder.File("reports"));

        first.Ingested.Should().BeTrue();
        second.Ingested.Should().BeFalse("the corpus with the same hash was ingested already");
        ExpectScores(first.Report);
        second.Report.Metrics.Should().Equal(first.Report.Metrics);
        first.Report.Mode.Should().Be("offline");
        File.Exists(json).Should().BeTrue();
        (await File.ReadAllTextAsync(html, Cancellation)).Should().Contain("Evaluation: three");
    }

    [Fact]
    public async Task A_run_that_records__is_replayed_with_no_model__to_the_same_scores()
    {
        var recording = new Recording(_folder.File("recordings"));
        var options = new RunOptions(_folder.File("three.json"), EvaluationMode.Record, recording.Folder, _folder.File("baseline.json"), _folder.File("reports"), UpdateBaseline: true);
        using var recorded = new StringWriter();
        using var replayed = new StringWriter();

        (await EvaluationCommand.RunAsync(options, recorded, Cancellation)).Should().BeTrue();
        recording.Exists.Should().BeTrue();
        (await EvaluationCommand.RunAsync(options with { Mode = EvaluationMode.Replay, UpdateBaseline = false }, replayed, Cancellation)).Should().BeTrue();

        recorded.ToString().Should().Contain("Suite three, strategy hybrid, mode record, judge lexical: 3 cases.");
        replayed.ToString().Should().Contain("Suite three, strategy hybrid, mode replay, judge lexical: 3 cases.").And.Contain("The quality gate passed.");
        ExpectScores(JsonSerializer.Deserialize<EvaluationReport>(await File.ReadAllTextAsync(_folder.File("reports/three.json"), Cancellation), EvaluationSuite.Json)!);
    }
}

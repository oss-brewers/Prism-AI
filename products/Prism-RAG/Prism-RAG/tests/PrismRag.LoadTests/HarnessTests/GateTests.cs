using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class GateTests
{
    [Fact]
    public void Every_gate_of_the_plan__names_its_requirement()
    {
        Gates.All.Select(gate => gate.Requirement).Should().Contain(
        [
            "NFR-PERF-001", "NFR-PERF-002", "NFR-PERF-003", "NFR-PERF-004", "NFR-PERF-005", "NFR-PERF-010",
            "NFR-SCALE-001", "NFR-SCALE-002", "NFR-SCALE-006", "NFR-SCALE-008", "NFR-SCALE-009", "Soak",
            "RAG-PERF-6", "RAG-PERF-7",
        ]);
        Gates.All.Select(gate => gate.Name).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData(399.9, true)]
    [InlineData(400, true)]
    [InlineData(400.1, false)]
    public void An_at_most_gate__passes_up_to_its_threshold(double measured, bool passes)
    {
        Gates.RetrievalP95.Passes(measured).Should().Be(passes);
    }

    [Theory]
    [InlineData(59.9, false)]
    [InlineData(60, true)]
    [InlineData(600, true)]
    public void An_at_least_gate__passes_from_its_threshold(double measured, bool passes)
    {
        Gates.IngestionTextPagesPerMinute.Passes(measured).Should().Be(passes);
    }

    [Fact]
    public void A_value_not_measured__fails()
    {
        Gates.RetrievalP50.Passes(double.NaN).Should().BeFalse();
    }

    [Fact]
    public void The_report__fails_on_an_enforced_gate_only__and_names_each_failure()
    {
        var report = new LoadReport("retrieval", LoadProfile.Smoke);
        report.Gate(Gates.RetrievalP50, 120);
        report.Gate(Gates.RetrievalP95, 450);
        report.Gate(Gates.ApiScaleEfficiency, 0.4);

        report.Results.Should().HaveCount(3);
        report.Results.Single(result => result.Gate == Gates.ApiScaleEfficiency).Enforced.Should().BeFalse("one machine cannot show linear scale");
        report.Failures.Should().ContainSingle().Which.Should().Contain("NFR-PERF-001").And.Contain("450").And.Contain("400");
    }

    [Fact]
    public async Task The_report__is_written_as_json_with_its_gates_and_notes()
    {
        var folder = Directory.CreateTempSubdirectory("prismrag-load-report-");
        try
        {
            var report = new LoadReport("chat", LoadProfile.Weekly);
            report.Gate(Gates.ChatOverheadP95, 310);
            report.Note("requests", 1_200);

            var path = await report.WriteAsync(folder.FullName, TestContext.Current.CancellationToken);

            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            Path.GetFileName(path).Should().Be("chat.json");
            text.Should().Contain("\"profile\": \"weekly\"").And.Contain("NFR-PERF-002").And.Contain("\"requests\": 1200");
            (await File.ReadAllTextAsync(Path.Combine(folder.FullName, "summary.md"), TestContext.Current.CancellationToken)).Should().Contain("| chat | NFR-PERF-002 |");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Scale_efficiency__is_the_throughput_of_n_against_n_times_one()
    {
        Measures.ScaleEfficiency([(1, 100), (2, 190), (4, 340)]).Should().BeApproximately(0.85, 0.0001);
        Measures.ScaleEfficiency([(1, 100)]).Should().Be(1);
    }

    [Fact]
    public void Fair_share__is_the_smallest_share_against_one_in_two_n()
    {
        // Four active workspaces: each must have at least 1/8 of the work done.
        Measures.FairShare([40, 30, 20, 10]).Should().BeApproximately(0.8, 0.0001);
        Measures.FairShare([25, 25, 25, 25]).Should().Be(2);
        Measures.FairShare([100, 0]).Should().Be(0);
    }
}

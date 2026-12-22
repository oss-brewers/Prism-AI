using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Migration.Execution;
using PrismRag.Migration.Planning;
using PrismRag.Migration.Reporting;

namespace PrismRag.Migration.Tests;

/// <summary>The executor and its ledger (FR-MIG-003), against a fake target that counts what it makes.</summary>
[Trait("Category", "Unit")]
public sealed class ImportExecutorTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-ledger-");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero));

    private string LedgerPath => Path.Combine(_folder.FullName, "ledger.json");

    public void Dispose() => _folder.Delete(recursive: true);

    private static ImportPlan Plan() => ImportPlanner.Plan(TestExports.Read(), TestExports.ScriptedOptions());

    private Task<MigrationReport> RunAsync(FakeTarget target, ImportPlan? plan = null) =>
        new ImportExecutor(target, ImportLedger.Open(LedgerPath), _time).RunAsync(plan ?? Plan(), TestExports.ScriptedOptions(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task Second_run_creates_nothing_new()
    {
        var target = new FakeTarget();

        var first = await RunAsync(target);
        var made = target.Created.Count;
        var second = await RunAsync(target);

        first.HasFailures.Should().BeFalse();
        first.Steps.Should().AllSatisfy(step => step.Outcome.Should().Be(StepOutcome.Created));
        made.Should().Be(Plan().Steps.Count);
        second.Steps.Should().AllSatisfy(step => step.Outcome.Should().Be(StepOutcome.Unchanged));
        second.Steps.Select(step => step.Target).Should().Equal(first.Steps.Select(step => step.Target), "the second run names what the first made");
        target.Created.Should().HaveCount(made, "the second run made nothing");
        target.Updated.Should().BeEmpty();

        var ledger = ImportLedger.Open(LedgerPath);
        ledger.Entries.Should().HaveCount(made);
        ledger.Find("dataset:kb-manuals")!.Should().Be(new LedgerEntry("fake-dataset-15", Plan().Find("dataset:kb-manuals")!.Fingerprint, StepKinds.Dataset, _time.GetUtcNow()));
        (await File.ReadAllTextAsync(LedgerPath, TestContext.Current.CancellationToken)).Should().Contain(ImportLedger.Format).And.NotContain("given-at-run-time");
    }

    [Fact]
    public async Task Partial_failure_resumes()
    {
        var target = new FakeTarget { Failing = { "dataset:kb-faq", "document:doc-returns" } };

        var first = await RunAsync(target);

        first.HasFailures.Should().BeTrue();
        Outcomes(first).Should().Contain(new Dictionary<string, StepOutcome>
        {
            ["dataset:kb-faq"] = StepOutcome.Failed,
            ["document:doc-faq"] = StepOutcome.Blocked,
            ["document:doc-returns"] = StepOutcome.Failed,
            ["agent:cv-router"] = StepOutcome.Blocked,
            ["dataset:kb-manuals"] = StepOutcome.Created,
            ["document:doc-warranty"] = StepOutcome.Created,
            ["assistant:dlg-support"] = StepOutcome.Created,
            ["agent:cv-qa"] = StepOutcome.Created,
        });
        first.Findings.Where(finding => finding.Kind == FindingKind.Error).Select(finding => finding.Message).Should().Contain(
        [
            "The fake target refuses dataset:kb-faq.",
            "Not tried: it needs Support FAQ (kb-faq) in Alice's team, which did not complete.",
        ]);

        target.Failing.Clear();
        _time.Advance(TimeSpan.FromHours(1));
        var second = await RunAsync(target);

        second.HasFailures.Should().BeFalse();
        Outcomes(second).Where(pair => pair.Value == StepOutcome.Created).Select(pair => pair.Key).Should().BeEquivalentTo(
            ["dataset:kb-faq", "document:doc-faq", "document:doc-returns", "agent:cv-router"], "only what the first run left is done");
        target.Created.GroupBy(key => key).Should().AllSatisfy(group => group.Should().ContainSingle($"{group.Key} is made once"));
        target.Created.Should().HaveCount(Plan().Steps.Count);
        ImportLedger.Open(LedgerPath).Find("dataset:kb-faq")!.At.Should().Be(_time.GetUtcNow());
    }

    [Fact]
    public async Task A_step_whose_source_changed_is_brought_up_to_date__or_reported_when_its_kind_is_not()
    {
        var target = new FakeTarget();
        await RunAsync(target);
        var plan = Plan();
        var changed = plan.Steps.Select(step => step switch
        {
            DatasetStep dataset when dataset.Key == "dataset:kb-manuals" => dataset with { Request = With(dataset.Request, "description", "Changed") },
            DocumentStep document when document.Key == "document:doc-warranty" => document with { Size = 99 },
            _ => step,
        }).ToList();

        var report = await RunAsync(target, plan with { Steps = changed });

        Outcomes(report)["dataset:kb-manuals"].Should().Be(StepOutcome.Updated);
        Outcomes(report)["document:doc-warranty"].Should().Be(StepOutcome.Unchanged);
        target.Updated.Should().Equal("dataset:kb-manuals", "document:doc-warranty");
        report.Findings.Should().ContainSingle(finding => finding.Kind == FindingKind.Warning && finding.Area == StepKinds.Document && finding.Message.StartsWith("It changed in the source", StringComparison.Ordinal));
        ImportLedger.Open(LedgerPath).Find("dataset:kb-manuals")!.Fingerprint.Should().Be(changed.Single(step => step.Key == "dataset:kb-manuals").Fingerprint);
        target.Created.Should().HaveCount(plan.Steps.Count, "an update makes nothing new");
    }

    [Fact]
    public async Task A_failed_update_does_not_hold_back_what_needs_the_resource()
    {
        var target = new FakeTarget();
        await RunAsync(target);
        var plan = Plan();
        var changed = plan.Steps.Select(step => step is DatasetStep dataset && dataset.Key == "dataset:kb-manuals" ? dataset with { Request = With(dataset.Request, "description", "Changed") } : step).ToList();
        target.FailingUpdates.Add("dataset:kb-manuals");

        var report = await RunAsync(target, plan with { Steps = changed });

        Outcomes(report)["dataset:kb-manuals"].Should().Be(StepOutcome.Failed);
        report.Steps.Single(step => step.Key == "dataset:kb-manuals").Target.Should().Be("fake-dataset-15", "the resource is still there");
        Outcomes(report).Where(pair => pair.Key != "dataset:kb-manuals").Should().AllSatisfy(pair => pair.Value.Should().Be(StepOutcome.Unchanged));
        ImportLedger.Open(LedgerPath).Find("dataset:kb-manuals")!.Fingerprint.Should().Be(plan.Find("dataset:kb-manuals")!.Fingerprint, "the next run tries the update again");
    }

    [Fact]
    public async Task A_model_that_failed_is_left_out_of_what_uses_it__with_a_warning()
    {
        var target = new FakeTarget { Failing = { "model:2" } };

        var report = await RunAsync(target);

        Outcomes(report)["model:2"].Should().Be(StepOutcome.Failed);
        Outcomes(report)["default:u-alice:embedding"].Should().Be(StepOutcome.Blocked);
        Outcomes(report)["dataset:kb-manuals"].Should().Be(StepOutcome.Created, "a dataset does not wait for its embedding model");
        target.Requests["dataset:kb-manuals"].ContainsKey("embeddingModel").Should().BeFalse();
        target.Requests["dataset:kb-faq"].ContainsKey("embeddingModel").Should().BeFalse();
        report.Findings.Should().Contain(finding => finding.Kind == FindingKind.Warning && finding.Subject.StartsWith("Product manuals", StringComparison.Ordinal) && finding.Message.StartsWith("Its embeddingModel was left out", StringComparison.Ordinal));
        target.Requests["assistant:dlg-support"]["chatModel"]!.GetValue<string>().Should().Be("scripted-chat@fixtureai@scripted", "the chat model completed");
    }

    [Fact]
    public async Task A_deployment_that_does_not_answer_fails_the_step__a_cancellation_stops_the_run()
    {
        var target = new FakeTarget { TimingOut = { "workspace:u-bob" } };

        var report = await RunAsync(target);

        Outcomes(report)["workspace:u-bob"].Should().Be(StepOutcome.Failed);
        report.Findings.Should().Contain(finding => finding.Message == "The deployment did not answer in time.");
        Outcomes(report)["dataset:kb-bob"].Should().Be(StepOutcome.Blocked);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var run = () => new ImportExecutor(new FakeTarget(), ImportLedger.InMemory(), _time).RunAsync(Plan(), new ImportOptions(), cancelled.Token);
        await run.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void Preview_shows_what_a_run_would_do()
    {
        var ledger = ImportLedger.Open(LedgerPath);
        var plan = Plan();
        ledger.Record("user:u-alice", new LedgerEntry("usr_1", plan.Steps[0].Fingerprint, StepKinds.User, _time.GetUtcNow()));
        ledger.Record("user:u-bob", new LedgerEntry("usr_2", "an older fingerprint", StepKinds.User, _time.GetUtcNow()));

        var report = ImportExecutor.Preview(plan, ledger);

        report.Steps.Select(step => step.Outcome).Should().StartWith([StepOutcome.Unchanged, StepOutcome.Planned, StepOutcome.Planned]);
        report.Steps[0].Target.Should().Be("usr_1");
        report.HasFailures.Should().BeFalse();
        var markdown = report.ToMarkdown("Migration plan");
        markdown.Should().StartWith("# Migration plan").And.Contain("| user | 0 | 0 | 1 | 2 | 0 | 0 |").And.Contain("## Not carried over (unmapped)").And.Contain("## To do after the import");
        var json = JsonNode.Parse(report.ToJson())!;
        json["steps"]!.AsArray().Should().HaveCount(plan.Steps.Count);
        json["steps"]![0]!["outcome"]!.GetValue<string>().Should().Be("unchanged");
        json["findings"]!.AsArray().Should().NotBeEmpty();
    }

    [Fact]
    public void A_ledger_of_another_format_is_refused()
    {
        File.WriteAllText(LedgerPath, "{\"format\":\"something\",\"entries\":{}}");
        var open = () => ImportLedger.Open(LedgerPath);
        open.Should().Throw<InvalidDataException>().WithMessage("*is not an import ledger of the format*");

        File.WriteAllText(LedgerPath, "not json");
        open.Should().Throw<InvalidDataException>().WithMessage("*is not an import ledger:*");

        var memory = ImportLedger.InMemory();
        memory.Record("user:x", new LedgerEntry("usr_x", "f", StepKinds.User, _time.GetUtcNow()));
        memory.Find("user:x")!.Target.Should().Be("usr_x");
    }

    private static Dictionary<string, StepOutcome> Outcomes(MigrationReport report) => report.Steps.ToDictionary(step => step.Key, step => step.Outcome);

    private static JsonObject With(JsonObject request, string name, string value)
    {
        var copy = (JsonObject)request.DeepClone();
        copy[name] = value;
        return copy;
    }

    /// <summary>A target that makes ids from a counter, fails or times out the steps it is told to, and records the requests it was sent.</summary>
    private sealed class FakeTarget : IImportTarget
    {
        private int _next;

        public HashSet<string> Failing { get; } = new(StringComparer.Ordinal);

        public HashSet<string> TimingOut { get; } = new(StringComparer.Ordinal);

        public HashSet<string> FailingUpdates { get; } = new(StringComparer.Ordinal);

        public List<string> Created { get; } = [];

        public List<string> Updated { get; } = [];

        public Dictionary<string, JsonObject> Requests { get; } = new(StringComparer.Ordinal);

        public Task<string> CreateAsync(PlanStep step, StepContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failing.Contains(step.Key))
            {
                throw new ImportTargetException(400, "fake.refused", $"The fake target refuses {step.Key}.");
            }

            if (TimingOut.Contains(step.Key))
            {
                throw new TaskCanceledException("The request timed out.");
            }

            foreach (var key in step.DependsOn)
            {
                context.Resolve(key).Should().StartWith("fake-", "a step runs after what it needs");
            }

            Requests[step.Key] = step switch
            {
                DatasetStep dataset => context.WithoutMissingModels(step, dataset.Request, dataset.Uses),
                AssistantStep assistant => context.WithoutMissingModels(step, assistant.Request, assistant.Uses),
                _ => [],
            };
            Created.Add(step.Key);
            return Task.FromResult($"fake-{step.Kind}-{++_next}");
        }

        public Task<bool> UpdateAsync(PlanStep step, string target, StepContext context, CancellationToken cancellationToken)
        {
            if (FailingUpdates.Contains(step.Key))
            {
                throw new ImportTargetException(412, "precondition.failed", $"The fake target refuses to change {step.Key}.");
            }

            Updated.Add(step.Key);
            return Task.FromResult(step is not DocumentStep);
        }
    }
}

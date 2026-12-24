namespace Prism.Agents.SampleTests;

/// <summary>WP-8.9 (design 13, section 2): each sample builds, has a README, and runs to its expected end with the scripted model, with no key
/// and no network; a sample whose real mode needs a container engine runs its stand-in here, and its real mode in the Integration tier.</summary>
[Trait("Category", "Samples")]
public sealed class SampleTests
{
    public static TheoryData<string> AllSamples => [.. Samples.All];

    [Theory]
    [MemberData(nameof(AllSamples))]
    public void Each_sample_builds_and_says_what_it_needs_and_how_to_run_it(string sample)
    {
        File.Exists(Samples.Program(sample)).Should().BeTrue("the sample is built with the tests");
        var readme = Path.Combine(Samples.Folder(sample), "README.md");
        File.Exists(readme).Should().BeTrue();
        File.ReadAllText(readme).Should().Contain("dotnet run", "the README says how to run the sample");
    }

    [Fact]
    public async Task Approvals_waits_for_a_leads_decision_on_the_in_process_host_and_applies_it()
    {
        var output = (await Samples.RunAsync("Approvals")).Succeeded();

        output.Should().Contain("Waiting for approval: refund_order {\"order\":\"42\",\"amount\":25} (A refund moves money.; approvers: user:lead)\n  approved by lead\n  Completed: Order 42: refunded 25.00.")
            .And.Contain("Waiting for approval: refund_order {\"order\":\"43\",\"amount\":900}")
            .And.Contain("  rejected by lead\n  Completed: I could not refund order 43: a lead declined it.");
    }

    [Fact]
    public async Task DurableApprovals_parks_a_run_on_Prism_AI_Workflow_and_a_lead_decides_it_from_the_queue()
    {
        var output = (await Samples.RunAsync("DurableApprovals")).Succeeded();

        output.Should().MatchRegex(@"Run [0-9a-f-]{36} waits for a lead's approval\.\n")
            .And.MatchRegex(@"In the queue: refund_order \{""order"":""42"",""amount"":25\} for run [0-9a-f-]{36}, assigned to lead\n  approved by lead\n  Completed: Order 42: refunded 25\.00\.");
    }

    [Fact]
    public async Task KnowledgeAgent_retrieves_as_the_user_and_resolves_the_answers_citations()
    {
        var output = (await Samples.RunAsync("KnowledgeAgent")).Succeeded();

        output.Should().Contain("Completed: Refunds are paid within 30 days of the return [1]. A gift is refunded as store credit [2].")
            .And.Contain("  source [1] Refund policy.pdf (dataset policies, page 2)")
            .And.Contain("  source [2] Refund policy.pdf (dataset policies, page 3)")
            .And.Contain("  citation [1] -> Refund policy.pdf")
            .And.Contain("  citation [2] -> Refund policy.pdf");
    }

    [Fact]
    public async Task CodeInterpreter_takes_a_file_in_and_gives_a_chart_out_on_the_stand_in()
    {
        var output = (await Samples.RunAsync("CodeInterpreter")).Succeeded();

        output.Should().Contain("Completed (stand-in): North sold the most (160)")
            .And.Contain("  file out: chart.svg (image/svg+xml, ")
            .And.Contain("a chart of 1 bar(s)", "the stand-in wrote the chart its script holds");
    }

    [Fact]
    public async Task MultiAgent_runs_a_sequential_and_a_concurrent_workflow_of_governed_agents()
    {
        var output = (await Samples.RunAsync("MultiAgent")).Succeeded();

        output.Should().Contain("Sequential: support, then the researcher")
            .And.Contain("  support: Order 42 is late: the carrier has not scanned it for three days.")
            .And.Contain("  researcher: The carrier reports the parcel lost in transit.")
            .And.Contain("Concurrent: both at once, their answers gathered.")
            .And.Contain("  support: Billing: a refund of the shipping fee is due.")
            .And.Contain("  researcher: Research: the carrier confirms the loss.");
    }

    [Fact]
    public async Task Server_serves_a_run_over_HTTP_on_the_in_process_test_server_and_refuses_an_anonymous_caller()
    {
        var output = (await Samples.RunAsync("Server", ["--self-test"])).Succeeded();

        output.Should().MatchRegex(@"POST /agents-api/agents/support/runs -> 202 Accepted, run [0-9a-f-]{36}\n")
            .And.MatchRegex(@"GET /agents-api/runs/[0-9a-f-]{36}/result -> completed: Order 42 left the warehouse on Monday\.\n")
            .And.Contain("Without credentials -> 401 Unauthorized")
            .And.Contain("GET /health/ready -> 200 OK");
    }

    [Fact]
    public async Task Evaluation_scores_the_set_and_finds_no_regression_against_its_baseline()
    {
        var output = (await Samples.RunAsync("Evaluation")).Succeeded();

        output.Should().Contain("refund-broken-order: passed (1.00; 3 step(s);")
            .And.Contain("where-is-my-order: passed (1.00; 2 step(s);")
            .And.Contain("Score 1.00: 2 of 2 case(s) passed.")
            .And.Contain("No regression against the baseline.");
    }
}

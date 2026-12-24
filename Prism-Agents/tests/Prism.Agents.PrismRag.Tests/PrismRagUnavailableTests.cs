using System.Net;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.6: when Prism-RAG cannot be reached (design 07, section 6.8; CTX-10) — exit criterion 5. A timeout, a refusal and an outage each
/// end the run with <c>knowledge.unavailable</c> under <see cref="KnowledgeFailure.FailRun"/>, saying which, or let it go on with a note to the model
/// under <see cref="KnowledgeFailure.Continue"/>; the timeout bounds the wait.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagUnavailableTests
{
    public static TheoryData<string, string> Faults => new()
    {
        { "refusal", "refused" },
        { "outage", "unavailable" },
        { "dropped", "unavailable" },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task Under_FailRun_the_run_ends_with_KnowledgeUnavailable_and_says_which(string fault, string cause)
    {
        var fake = Faulty(fault);
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("never"));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        (run.Status, run.EndReason, run.Result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable, AgentErrorCodes.KnowledgeUnavailable));
        run.Result.Error.Message.Should().Contain(cause == "refused" ? "refused" : fault == "dropped" ? "could not be reached" : "failed");
        host.Model("helper").Requests.Should().BeEmpty("an agent built to answer from documents does not answer without them");
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task Under_Continue_the_run_goes_on_with_a_note_that_says_why(string fault, string cause)
    {
        var fake = Faulty(fault);
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { OnUnavailable = KnowledgeFailure.Continue })), Connected(),
            ScriptedSteps.Answer("I could not consult the documents."));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        KnowledgeBlock(host).Should().Contain("Knowledge was not available").And.Contain($"({cause})");
        run.Result.Sources.Should().BeEmpty();
    }

    [Fact]
    public async Task A_timeout_bounds_the_wait_and_ends_the_run_saying_it_timed_out()
    {
        var fake = FakePrismRag.Standard();
        fake.Hang = true;
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { Timeout = TimeSpan.FromSeconds(10) })), Connected(),
            ScriptedSteps.Answer("never"));
        var received = fake.Received;

        var handle = await host.Runner.StartAsync(AsAnn("refunds"), Ct);
        await received.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        host.Advance(TimeSpan.FromSeconds(11));
        var result = await handle.WaitAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (result.Status, result.EndReason).Should().Be((RunStatus.Failed, RunEndReason.KnowledgeUnavailable));
        result.Error!.Message.Should().Contain("did not answer").And.Contain("10 seconds");
        result.Error.Metadata!["provider"].Should().Be("prism-rag");
    }

    [Fact]
    public async Task A_timeout_under_Continue_lets_the_run_go_on()
    {
        var fake = FakePrismRag.Standard();
        fake.Hang = true;
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(o => Policies(o) with { OnUnavailable = KnowledgeFailure.Continue })), Connected(),
            ScriptedSteps.Answer("I could not look."));
        var received = fake.Received;

        var handle = await host.Runner.StartAsync(AsAnn("refunds"), Ct);
        await received.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        host.Advance(TimeSpan.FromSeconds(11));
        var result = await handle.WaitAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        result.Status.Should().Be(RunStatus.Completed);
        KnowledgeBlock(host).Should().Contain("(timeout)");
    }

    private static FakePrismRag Faulty(string fault)
    {
        var fake = FakePrismRag.Standard();
        switch (fault)
        {
            case "refusal":
                fake.FailWith = HttpStatusCode.Forbidden;
                break;
            case "outage":
                fake.FailWith = HttpStatusCode.BadGateway;
                break;
            default:
                fake.Unreachable = true;
                break;
        }

        return fake;
    }
}

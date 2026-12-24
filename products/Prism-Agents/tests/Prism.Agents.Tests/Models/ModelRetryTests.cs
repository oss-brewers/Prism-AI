using Prism.Agents.Models;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: retry is Prism Gateway's alone (design 05, section 5.2; MDL-5, STA-15, ADR-014). A failure the gateway recovered is one
/// step; one it did not ends the step and nothing above the gateway calls again; and the gateway's deadline is the run's remaining time.</summary>
[Trait("Category", "Component")]
public sealed class ModelRetryTests
{
    private static readonly ModelRef Helper = ModelRef.Parse("scripted/helper");

    [Fact]
    public async Task A_transient_failure_that_the_gateway_recovered_is_one_step_with_more_than_one_attempt()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedResponse.Failing(new ModelUnavailableException("503", Helper, null, null)), ScriptedSteps.Answer("Order 42 left on Monday."))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();

        var response = await host.Time.DriveAsync(Chain(host, context, journal).Client.GetResponseAsync([Ask()], cancellationToken: Ct));

        response.Text.Should().Be("Order 42 left on Monday.");
        host.Model("helper").Calls.Should().Be(2, "the gateway retried");
        recording.Requests.Should().ContainSingle("the step asked for one client");
        var recorded = journal.Recorded.Should().ContainSingle().Which;
        recorded.Report.Attempts.Should().Be(2);
        journal.Records.Values.Single().Attempts.Should().Be(2);
    }

    [Fact]
    public async Task A_failure_after_the_gateways_retries_ends_the_step_and_nothing_calls_again()
    {
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", ScriptedResponse.Failing(new ModelUnavailableException("503", Helper, TimeSpan.FromSeconds(2), null)) with { Repeat = true })
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .WithModelGateway(g => g.WithSetting("Retry:MaxAttempts", "3"))
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();
        var chain = Chain(host, context, journal);

        var call = () => host.Time.DriveAsync(chain.Client.GetResponseAsync([Ask()], cancellationToken: Ct));

        var exception = (await call.Should().ThrowAsync<ModelUnavailableException>()).Which;
        host.Model("helper").Calls.Should().Be(3, "the gateway's three attempts, and none of Prism-Agents' own");
        context.RequestsInStep.Should().Be(1);
        journal.Recorded.Should().BeEmpty("nothing is recorded as the step's response");
        context.Budget.OpenReservations.Should().Be(0);
        var failure = ModelErrorMapper.Map(exception, context.ActiveTimeEnded())!;
        failure.EndReason.Should().Be(RunEndReason.ModelFailed);
        failure.Error.Should().Match<AgentError>(e => e.Code == AgentErrorCodes.ModelUnavailable && e.Retryable && e.RetryAfter == TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task The_deadline_is_the_runs_remaining_active_time_and_a_call_past_it_ends_the_run_on_its_time_limit()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModel("helper", new ScriptedResponse { Text = "late", Delay = TimeSpan.FromMinutes(5) })
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").WithLimits(l => l with { MaxActiveTime = TimeSpan.FromMinutes(10) }))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        var used = TimeSpan.FromMinutes(9);
        context.BeginStep(3, context.Agent.Limits.MaxActiveTime - used);
        var start = host.Time.GetUtcNow();

        // The clock goes no further than 90 seconds: the response, five minutes away, can only end by the deadline at one minute.
        var call = () => host.Time.DriveAsync(Chain(host, context).Client.GetResponseAsync([Ask()], cancellationToken: Ct), TimeSpan.FromSeconds(5),
            limit: start + TimeSpan.FromSeconds(90));

        var exception = (await call.Should().ThrowAsync<ModelException>()).Which;
        recording.Requests.Single().Deadline.Should().Be(start + TimeSpan.FromMinutes(1));
        (host.Time.GetUtcNow() - start).Should().BeLessThan(TimeSpan.FromMinutes(2), "no attempt runs beyond the deadline");
        var failure = ModelErrorMapper.Map(exception, context.ActiveTimeEnded())!;
        (failure.Error.Code, failure.EndReason).Should().Be((AgentErrorCodes.RunTimeLimit, RunEndReason.TimeLimit));
    }
}

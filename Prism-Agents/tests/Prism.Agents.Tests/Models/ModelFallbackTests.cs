using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: the agent names its fallbacks, and the gateway falls back (design 05, section 5.3; MDL-6). The step records the model that
/// answered and that it failed over.</summary>
[Trait("Category", "Component")]
public sealed class ModelFallbackTests
{
    [Fact]
    public async Task The_definitions_fallbacks_reach_the_request_in_order()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModels(p =>
            {
                p.AddChatModel("primary").Enqueue(ScriptedSteps.Answer("ok"));
                p.AddChatModel("second");
                p.AddChatModel("third");
            })
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/primary").WithFallback("scripted/third", "scripted/second"))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));

        await Chain(host, context).Client.GetResponseAsync([Ask()], cancellationToken: Ct);

        recording.Requests.Single().Fallbacks.Should().Equal(ModelRef.Parse("scripted/third"), ModelRef.Parse("scripted/second"));
    }

    [Fact]
    public async Task A_response_from_a_fallback_records_that_it_failed_over_and_the_model_that_answered()
    {
        await using var host = await AgentTestHost.Create()
            .WithModels(p =>
            {
                p.AddChatModel("primary").Enqueue(ScriptedResponse.Failing(new ModelUnavailableException("503", ModelRef.Parse("scripted/primary"), null, null)) with { Repeat = true });
                p.AddChatModel("backup").Enqueue(ScriptedSteps.Answer("Order 42 left on Monday."));
            })
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/primary").WithFallback("scripted/backup"))
            .WithModelGateway(g => g.WithSetting("Retry:MaxAttempts", "1"))
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(0, TimeSpan.FromMinutes(10));
        var journal = new MemoryJournal();

        var response = await host.Time.DriveAsync(Chain(host, context, journal).Client.GetResponseAsync([Ask()], cancellationToken: Ct));

        response.Text.Should().Be("Order 42 left on Monday.");
        var report = journal.Recorded.Single().Report;
        report.Model.Should().Be("scripted/backup");
        report.FailedOver.Should().Equal("scripted/primary");
        report.FellBack.Should().BeTrue();
        var record = journal.Records.Values.Single();
        (record.Model, record.FailedOver).Should().Be(("scripted/backup", true));
    }
}

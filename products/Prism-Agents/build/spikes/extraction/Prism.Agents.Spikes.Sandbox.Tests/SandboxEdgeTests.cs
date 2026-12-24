using Prism.Agents.Spikes.Sandbox;

// Lifted from Prism-RAG tests/PrismRag.Plugins.Sandbox.Tests/SandboxEdgeTests.cs: RemoteSandboxEdgeTests. Only the namespaces changed, but for
// the lines marked "Spike:". CodeRunsTests, in the same file, tests the Code plugin's helpers and the canvas's code node (PrismRag.Plugins.Tools.Code,
// PrismRag.Plugins.Nodes), which are not parts of this spike, and is left behind.
namespace Prism.Agents.Spikes.Sandbox.Tests;

/// <summary>The remote sandbox's settings, failures and health against the fake executor.</summary>
[Trait("Category", "Component")]
public sealed class RemoteSandboxEdgeTests(RemoteSandboxFixture fixture) : IClassFixture<RemoteSandboxFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // Spike: Prism-RAG's case "The_request_settings_override_the_address_token_and_time__and_an_input_that_is_not_JSON_goes_as_text" gave the
    // address, the token and the time limit as request.Settings (an administrator's saved settings), which are left behind. The address, the
    // token and the time come from the options here; the input that is not JSON, and the time sent, are asserted as before.
    [Fact]
    public async Task The_options_give_the_address_token_and_time__and_an_input_that_is_not_JSON_goes_as_text()
    {
        var options = new RemoteSandboxOptions { Url = new Uri(fixture.Executor.Address.ToString().TrimEnd('/')), Token = FakeExecutor.Token, TimeoutSeconds = 7 };
        options.Languages.Clear();
        options.Languages.Add("script");
        var sandbox = new RemoteSandbox(fixture.Clients, options);
        var request = new SandboxRequest("script", "inputs")
        {
            Inputs = new Dictionary<string, string> { ["word"] = "plain text", ["n"] = "2" },
        };

        var result = await sandbox.ExecuteAsync(request, Cancellation);

        result.StandardOutput.Should().Be("""{"word":"plain text","n":2}|7000""");
    }

    [Fact]
    public async Task No_address__a_refusal__a_wrong_token__a_failure_and_an_unreachable_executor__are_port_errors()
    {
        await FluentActions.Awaiting(() => fixture.Create(null, null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>().WithMessage("*no executor address*");
        await FluentActions.Awaiting(() => fixture.Create(new Uri("ftp://example.org/"), null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => fixture.Create(fixture.Executor.Address, "wrong").ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>().WithMessage("*401*");
        await FluentActions.Awaiting(() => fixture.Create(new Uri("http://127.0.0.1:1/"), null).ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<TransientPortException>();
        fixture.Executor.Refuse = 503;
        try
        {
            await FluentActions.Awaiting(() => fixture.Remote.ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<TransientPortException>().WithMessage("*503*refused on purpose*");
            fixture.Executor.Refuse = 422;
            await FluentActions.Awaiting(() => fixture.Remote.ExecuteAsync(new SandboxRequest("script", "print x"), Cancellation)).Should().ThrowAsync<PermanentPortException>();
        }
        finally
        {
            fixture.Executor.Refuse = null;
        }
    }

    [Fact]
    public async Task Health__is_unhealthy_without_an_address__with_a_wrong_token__and_when_the_executor_cannot_be_reached()
    {
        // Spike: HealthReport.State == HealthState.X became SandboxHealth.Healthy.
        (await fixture.Create(null, null).CheckHealthAsync(Cancellation)).Healthy.Should().BeFalse();
        (await fixture.Create(fixture.Executor.Address, "wrong").CheckHealthAsync(Cancellation)).Description.Should().Contain("401");
        (await fixture.Create(new Uri("http://127.0.0.1:1"), null).CheckHealthAsync(Cancellation)).Healthy.Should().BeFalse();
        (await fixture.Create(new Uri(fixture.Executor.Address.ToString().TrimEnd('/')), FakeExecutor.Token).CheckHealthAsync(Cancellation)).Healthy.Should().BeTrue();
    }
}

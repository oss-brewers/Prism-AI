using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-8.5, <c>IsolationLevelProbeTests</c> (SBX-3; design 10, section 2; adds to WP-6.1's): <c>prism-agents sandbox probe</c> reports,
/// for each provider of the host's composition, the level that the provider's own probe returns on the machine, never the level its configuration
/// names; and fails when a probe fails, when no provider reaches the deployment's minimum, and when none is configured.</summary>
[Trait("Category", "Component")]
public sealed class IsolationLevelProbeTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sandbox_probe_reports_the_level_each_providers_own_probe_returns()
    {
        var container = new FakeSandboxProvider(SandboxIsolation.VirtualMachine, "container");
        container.Descriptor = container.Descriptor with { ConfiguredIsolation = SandboxIsolation.SharedKernel };
        var remote = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "remote");
        remote.Descriptor = remote.Descriptor with { ConfiguredIsolation = SandboxIsolation.VirtualMachine };
        var composition = new TestComposition(b =>
        {
            b.Services.AddSingleton<ISandboxProvider>(container);
            b.Services.AddSingleton<ISandboxProvider>(remote);
        });

        var (Code, Out, Err) = await RunAsync(composition, "sandbox", "probe", "--host", "host.dll", "--no-environment-variables");
        var json = await RunAsync(composition, "sandbox", "probe", "--host", "host.dll", "--no-environment-variables", "--json");

        Code.Should().Be(PrismAgentsCli.Success);
        Out.Should().Contain("container: VirtualMachine established on this machine (configured SharedKernel)")
            .And.Contain("remote: SharedKernel established on this machine (configured VirtualMachine)");
        (container.ProbeCount, remote.ProbeCount).Should().Be((2, 2), "each run of the command asks each provider's own probe");
        var providers = JsonNode.Parse(json.Out)!["providers"]!.AsArray();
        providers.Select(p => ((string?)p!["provider"], (string?)p["probed"])).Should().Equal(("container", "VirtualMachine"), ("remote", "SharedKernel"));
    }

    [Fact]
    public async Task Sandbox_probe_fails_when_a_probe_fails_when_no_provider_meets_the_minimum_and_when_none_is_configured()
    {
        var broken = new FakeSandboxProvider(id: "broken") { ProbeFailure = new InvalidOperationException("the engine does not answer") };
        var weak = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "weak") { ProbedIsolation = SandboxIsolation.None };

        var (Code, Out, Err) = await RunAsync(new TestComposition(b => b.Services.AddSingleton<ISandboxProvider>(broken)), "sandbox", "probe", "--host", "h.dll", "--no-environment-variables");
        var below = await RunAsync(new TestComposition(b => b.Services.AddSingleton<ISandboxProvider>(weak)), "sandbox", "probe", "--host", "h.dll", "--no-environment-variables", "--json");
        var none = await RunAsync(new TestComposition(_ => { }), "sandbox", "probe", "--host", "h.dll", "--no-environment-variables");
        var noHost = await RunAsync(new TestComposition(_ => { }), "sandbox", "probe", "--no-environment-variables");

        Code.Should().Be(PrismAgentsCli.Failure);
        Out.Should().Contain("broken: the probe failed").And.Contain("the engine does not answer");
        below.Code.Should().Be(PrismAgentsCli.Failure);
        ((bool?)JsonNode.Parse(below.Out)!["providers"]![0]!["meetsMinimum"]).Should().BeFalse();
        none.Code.Should().Be(PrismAgentsCli.Failure);
        none.Out.Should().Contain("registers no sandbox provider");
        noHost.Out.Should().Contain("give the host's assembly with --host");
    }

    private async Task<(int Code, string Out, string Err)> RunAsync(TestComposition composition, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var host = new CliHost(output, error, new Dictionary<string, string?>(), _time, Substitute.For<ICliDatabase>()) { Loader = new Loader(composition) };
        var code = await host.RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class Loader(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }
}

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Tests.Sandboxes.Sandboxes;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.1: the isolation level is measured, not taken from configuration (design 10, section 2; SBX-3): the probe's result is cached per
/// provider, a provider that claims a level its probe does not confirm is reported at the probed level, a probe that fails is not kept and
/// no code runs meanwhile, and what is acquired carries the level used.</summary>
[Trait("Category", "Component")]
public sealed class IsolationLevelProbeTests
{
    [Fact]
    public async Task The_probes_result_is_cached_per_provider()
    {
        var first = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "first");
        var second = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel, "second");
        var (services, policy) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, null, first, second);
        await using var _ = services;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => policy.Sandbox.PlanAsync(Request(), Ct).AsTask()));
        await policy.Sandbox.CheckAgentAsync(CodeAgent(), Ct);
        (first.ProbeCount, second.ProbeCount).Should().Be((1, 1), "each provider is probed once in a process");
        first.ProbedIsolation = SandboxIsolation.VirtualMachine;
        (await policy.Probe.GetAsync(first, Ct)).Should().Be(SandboxIsolation.SharedKernel, "the level is measured once, not asked again");
    }

    [Fact]
    public async Task A_provider_that_claims_a_level_its_probe_does_not_confirm_is_reported_at_the_probed_level()
    {
        var logs = new Logs();
        var claiming = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "container");
        claiming.Descriptor = claiming.Descriptor with { ConfiguredIsolation = SandboxIsolation.UserSpaceKernel };
        var (services, policy) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, logs, claiming);
        await using var _ = services;
        (await policy.Probe.GetAsync(claiming, Ct)).Should().Be(SandboxIsolation.SharedKernel);
        var errors = await policy.Sandbox.CheckAgentAsync(CodeAgent(), Ct);
        errors.Should().ContainSingle().Which.Message.Should().Contain("gives SharedKernel", "the configuration's claim is not the level");
        logs.Warnings.Should().ContainSingle(w => w.Contains("configured for UserSpaceKernel", StringComparison.Ordinal) && w.Contains("reported at SharedKernel", StringComparison.Ordinal));

        var undefined = new FakeSandboxProvider((SandboxIsolation)42, "odd");
        (await policy.Probe.GetAsync(undefined, Ct)).Should().Be(SandboxIsolation.None, "a level the port does not define is no isolation");
    }

    [Fact]
    public async Task A_probe_that_fails_runs_no_code_and_is_tried_again()
    {
        var provider = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel) { ProbeFailure = new TransientPortException("the engine did not answer") };
        var (services, policy) = Create(null, null, provider);
        await using var _ = services;
        var plan = () => policy.Sandbox.PlanAsync(Request(), Ct).AsTask();
        var refusal = (await plan.Should().ThrowAsync<AgentException>()).Which;
        (refusal.Error.Code, refusal.Error.Retryable).Should().Be((AgentErrorCodes.SandboxUnavailable, true));
        refusal.InnerException.Should().BeOfType<TransientPortException>();
        (await policy.Sandbox.CheckAgentAsync(CodeAgent(), Ct)).Should().ContainSingle().Which.Message.Should().Contain("could not be established");
        provider.Acquired.Should().BeEmpty();
        provider.ProbeFailure = null;
        (await policy.Sandbox.PlanAsync(Request(), Ct)).ProbedIsolation.Should().Be(SandboxIsolation.UserSpaceKernel, "a failure is not kept");
    }

    [Fact]
    public async Task What_is_acquired_carries_the_level_used_and_the_spec()
    {
        var provider = new FakeSandboxProvider(SandboxIsolation.VirtualMachine, "kata");
        var (services, policy) = Create(o => o.Sandbox.IdleLimit = TimeSpan.FromMinutes(3), null, provider);
        await using var _ = services;
        var request = Request();
        var acquired = await policy.Sandbox.AcquireAsync(request, Ct);
        await using var sandbox = acquired.Sandbox;
        (acquired.ProviderId, acquired.Isolation).Should().Be(("kata", SandboxIsolation.VirtualMachine));
        (acquired.Spec.Tenant, acquired.Spec.Session, acquired.Spec.IdleLimit, acquired.Spec.Limits).Should().Be((Acme, request.Session, TimeSpan.FromMinutes(3), SandboxLimits.Default));
        provider.Acquired.Should().ContainSingle().Which.Should().Be(acquired.Spec);
    }

    [Fact]
    public async Task A_multi_tenant_host_that_lowers_the_minimum_to_a_shared_kernel_is_warned_at_start()
    {
        var logs = new Logs();
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Logging.AddProvider(logs);
        builder.Services.AddPrismAgents(o => o.Sandbox.MinimumIsolation = SandboxIsolation.SharedKernel);
        using var host = builder.Build();
        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
        logs.Warnings.Should().ContainSingle(w => w.Contains("Prism:Agents:Sandbox:MinimumIsolation is SharedKernel", StringComparison.Ordinal));
    }

    private sealed class Logs : ILoggerProvider
    {
        private readonly List<string> _warnings = [];

        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (_warnings)
                {
                    return [.. _warnings];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => new Logger(this);

        public void Dispose()
        {
        }

        private sealed class Logger(Logs logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                {
                    lock (logs._warnings)
                    {
                        logs._warnings.Add(formatter(state, exception));
                    }
                }
            }
        }
    }
}

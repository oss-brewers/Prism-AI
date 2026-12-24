using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Conformance.Tests;

// WP-1.8: TCK-RUNHOST on the in-process host, which declares OperatorSuspend and Erase and is not durable (design 08, sections 2 and 8). The
// Prism AI Workflow host derives the suite in WP-4.1, with the durable group. WP-4.3: the host tells its lifecycle handlers, which the fixture records.

/// <summary>The in-process host of a container with the engine's defaults and the in-memory stores, over the suite's stepper.</summary>
public sealed class InProcessRunHostFixture : IRunHostFixture
{
    public ValueTask<IRunHostUnderTest> StartAsync(IRunStepper stepper, CancellationToken ct)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.RunHost.InProcess.RetryDelay = TimeSpan.Zero);
        services.Replace(ServiceDescriptor.Singleton(stepper));
        var lifecycle = new RecordingLifecycleHandler();
        services.AddSingleton<IRunLifecycleHandler>(lifecycle);
        return ValueTask.FromResult<IRunHostUnderTest>(new UnderTest(services.BuildServiceProvider(), lifecycle));
    }

    private sealed class UnderTest(ServiceProvider services, RecordingLifecycleHandler lifecycle) : IRunHostUnderTest
    {
        public IRunHost Host { get; } = services.GetRequiredService<IRunHost>();

        public RecordingLifecycleHandler Lifecycle { get; } = lifecycle;

        public async ValueTask AdmitAsync(TenantId tenant, RunId run, CancellationToken ct)
        {
            var at = TimeProvider.System.GetUtcNow();
            await services.GetRequiredService<IRunStore>().CreateAsync(tenant, new NewRun
            {
                Id = run,
                Session = SessionId.New(TimeProvider.System),
                SessionDefaults = new NewSession { EntryAgent = "scripted", CreatedAt = at },
                AgentName = "scripted",
                AgentVersion = "1",
                ConfigHash = "c0ffee",
                RequestHash = "request",
                Limits = RunLimits.Default,
                CreatedAt = at,
            }, ct);
        }

        public ValueTask<IRunHost?> StartSecondInstanceAsync(IRunStepper stepper, CancellationToken ct) => ValueTask.FromResult<IRunHost?>(null);

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class InProcessRunHostConformance(InProcessRunHostFixture fixture)
    : RunHostConformanceTests<InProcessRunHostFixture>(fixture), IClassFixture<InProcessRunHostFixture>;

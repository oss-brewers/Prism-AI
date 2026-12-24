using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow.Tests;

// WP-4.1: TCK-RUNHOST on the Prism AI Workflow host with Prism AI Workflow's in-memory stores, the durable group included, with a second
// instance over the same stores (design 08, section 8). The durable cases on persistent stores run in WP-4.13.

/// <summary>The Prism AI Workflow host over the suite's stepper, in a rig of in-memory stores. The suite's runs name the agent <c>scripted</c>
/// at version <c>1</c>, which no catalogue holds: a source of the fixture's answers with its run graph, ahead of the host's.</summary>
public sealed class PrismWorkflowRunHostFixture : IRunHostFixture, IAsyncDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentBag<WorkflowHostRig> _rigs = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var rig in _rigs)
        {
            await rig.DisposeAsync();
        }
    }

    public async ValueTask<IRunHostUnderTest> StartAsync(IRunStepper stepper, CancellationToken ct)
    {
        var rig = new WorkflowHostRig();
        _rigs.Add(rig);
        var lifecycle = new RecordingLifecycleHandler();
        await rig.StartAsync("tck-a", o => Configure(o, stepper, lifecycle));
        return new UnderTest(rig, lifecycle);
    }

    internal static void Configure(WorkflowProcessOptions options, IRunStepper stepper, RecordingLifecycleHandler? lifecycle)
    {
        options.Stepper = stepper;
        options.Workflow = host => host.ConfigureServices(services => services.AddSingleton<IWorkflowDefinitionSource>(new ScriptedAgentSource()));
        options.Services = services =>
        {
            if (lifecycle is not null)
            {
                services.AddSingleton<IRunLifecycleHandler>(lifecycle);
            }
        };
    }

    private sealed class UnderTest(WorkflowHostRig rig, RecordingLifecycleHandler lifecycle) : IRunHostUnderTest
    {
        public IRunHost Host { get; } = rig.Processes[0].Host;

        public RecordingLifecycleHandler Lifecycle { get; } = lifecycle;

        public async ValueTask AdmitAsync(TenantId tenant, RunId run, CancellationToken ct) =>
            await Admission.CreateAsync(rig.Processes[0].Services.GetRequiredService<IRunStore>(), tenant, run, "scripted", "1", ct);

        public async ValueTask<IRunHost?> StartSecondInstanceAsync(IRunStepper stepper, CancellationToken ct) =>
            (await rig.StartAsync("tck-b", o => Configure(o, stepper, null))).Host;

        // The first process stops; a second one, which a durable case started, stops with the fixture.
        public ValueTask DisposeAsync() => rig.Processes[0].DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class PrismWorkflowRunHostConformance(PrismWorkflowRunHostFixture fixture)
    : RunHostConformanceTests<PrismWorkflowRunHostFixture>(fixture), IClassFixture<PrismWorkflowRunHostFixture>;

/// <summary>Answers the run graph of an agent no catalogue holds, for the suite's scripted runs.</summary>
internal sealed class ScriptedAgentSource : IWorkflowDefinitionSource
{
    public ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken cancellationToken) =>
        ValueTask.FromResult(AgentRunWorkflow.AgentOf(lookup.Name) is { } agent && (agent == "scripted" || agent.StartsWith("scripted-", StringComparison.Ordinal))
            ? new ResolvedWorkflow(new AgentRunWorkflow(agent, lookup.Version ?? "1", []))
            : null);
}

/// <summary>Creates runs as admission would.</summary>
internal static class Admission
{
    public static async ValueTask CreateAsync(IRunStore runs, TenantId tenant, RunId run, string agent, string version, CancellationToken ct, UserId? user = null)
    {
        var at = TimeProvider.System.GetUtcNow();
        await runs.CreateAsync(tenant, new NewRun
        {
            Id = run,
            Session = SessionId.New(TimeProvider.System),
            SessionDefaults = new NewSession { EntryAgent = agent, CreatedAt = at },
            AgentName = agent,
            AgentVersion = version,
            ConfigHash = "c0ffee",
            RequestHash = "request",
            Limits = RunLimits.Default,
            CreatedAt = at,
            User = user,
        }, ct);
    }
}

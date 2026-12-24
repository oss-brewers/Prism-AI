using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Gateway.Testing;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>Processes whose runs are advanced by the conformance kit's <see cref="ScriptedRunStepper"/>: the agent <c>scripted</c> at version
/// <c>1</c> is registered in the catalogue, so that Prism AI Workflow resolves its run graph as it does any agent's, and the stepper replaces
/// the engine's.</summary>
public sealed class ScriptedHost : IAsyncDisposable
{
    private readonly GatewayTestHost _models;

    private ScriptedHost(GatewayTestHost models) => _models = models;

    public static TenantId Tenant { get; } = new("tenant-scripted");

    public static async Task<ScriptedHost> CreateAsync() =>
        new(await GatewayTestHost.Create().WithTenant(Tenant.Value).StartingAt(DateTimeOffset.UtcNow).WithModel("helper", []).BuildAsync());

    /// <summary>What a process of such a rig runs.</summary>
    public Action<DurableProcessOptions> Process(IRunStepper stepper, RecordingLifecycleHandler? lifecycle = null, Action<DurableProcessOptions>? more = null) => o =>
    {
        o.Stepper = stepper;
        o.Agents = a => a.Tenancy.SingleTenant(Tenant.Value);
        o.AgentsBuilder = (agents, _) => agents.AddAgent("scripted", a => a.WithVersion("1").WithInstructions("A scripted agent.").UseModel("scripted/helper"));
        o.Services = (services, _) =>
        {
            services.AddSingleton(_models.Gateway);
            services.AddSingleton(_models.Catalogue);
            if (lifecycle is not null)
            {
                services.AddSingleton<IRunLifecycleHandler>(lifecycle);
            }
        };
        more?.Invoke(o);
    };

    /// <summary>Admits a run of the scripted agent and starts it on the process.</summary>
    public static async Task<RunId> StartAsync(DurableProcess process, ScriptedRunStepper stepper, CancellationToken ct, params ScriptedAdvance[] script)
    {
        var run = new RunId(Guid.NewGuid().ToString("N"));
        stepper.Script(run, script);
        await AdmitAsync(process.Get<IRunStore>(), Tenant, run, ct);
        await process.Host.StartAsync(new RunHostStartRequest(run, Tenant, "scripted", "1", "tester", RunStartMode.Interactive, null), ct);
        return run;
    }

    /// <summary>Creates a run as admission would.</summary>
    public static async ValueTask AdmitAsync(IRunStore runs, TenantId tenant, RunId run, CancellationToken ct)
    {
        var at = TimeProvider.System.GetUtcNow();
        await runs.CreateAsync(tenant, new NewRun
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

    /// <summary>The run's state on a host, once it holds.</summary>
    public static async Task<RunHostState> StateAsync(IRunHost host, RunId run, Func<RunHostState, bool> until, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            if (await host.GetStateAsync(Tenant, run, patience.Token) is { } state && until(state))
            {
                return state;
            }

            await Task.Delay(10, patience.Token);
        }
    }

    public static Task<RunHostState> EndedAsync(IRunHost host, RunId run, CancellationToken ct) =>
        StateAsync(host, run, s => s.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled, ct);

    public ValueTask DisposeAsync() => _models.DisposeAsync();
}

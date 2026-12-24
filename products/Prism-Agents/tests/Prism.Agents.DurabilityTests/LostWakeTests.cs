using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-9.7 (STA-2, NFR-REL-4; the flaky <c>RestoreTests</c> case): Prism AI Workflow stores a decision or an answer and then, in a write of
/// its own, wakes the parked instance. A process that dies between the two writes, or a backup taken between them, leaves a decided approval or
/// an answered question beside an instance that is still parked, and a parked instance with no lease is never claimed. The run host's
/// <c>ParkedRunWakeSweep</c> wakes such an instance. Here the process that decides loses its wake (its instance store drops the transition
/// out of the park, as a process that died just after the decision would), and is then killed; the run must still resume on the worker.</summary>
public abstract class LostWakeCases
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected abstract Task<DurableBackend> BackendAsync();

    [Fact]
    public async Task A_run_whose_approval_was_decided_by_a_process_that_died_before_the_wake_resumes()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var worker = await rig.StartAsync("worker", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(worker, stepper, Ct, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(worker.Host, run, s => s.Status == RunStatus.WaitingForApproval, Ct);

        var decider = await rig.StartAsync("decider", host.Process(stepper, more: LosesItsWakes));
        await decider.Host.AnswerAsync(ScriptedHost.Tenant, run, new RequestAnswer("r1", ApprovalOutcome.Approve("lead"), null, "lead", DateTimeOffset.UtcNow), Ct);
        await decider.KillAsync();

        (await ScriptedHost.EndedAsync(worker.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Should().HaveCount(2);
        stepper.Advances(run)[1].Answers.Should().ContainSingle(a => a.RequestId == "r1");
    }

    [Fact]
    public async Task A_run_whose_question_was_answered_by_a_process_that_died_before_the_wake_resumes()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var worker = await rig.StartAsync("worker", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(worker, stepper, Ct, ScriptedAdvance.WaitFor(new PendingRequest("q1", PendingRequestKind.Input) { Question = "Which order?" }),
            ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(worker.Host, run, s => s.Status == RunStatus.WaitingForInput, Ct);

        var decider = await rig.StartAsync("decider", host.Process(stepper, more: LosesItsWakes));
        await decider.Host.AnswerAsync(ScriptedHost.Tenant, run, new RequestAnswer("q1", null, JsonElement.Parse("\"42\""), "cust-1", DateTimeOffset.UtcNow), Ct);
        await decider.KillAsync();

        (await ScriptedHost.EndedAsync(worker.Host, run, Ct)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Should().HaveCount(2);
        stepper.Advances(run)[1].Answers.Should().ContainSingle(a => a.RequestId == "q1");
    }

    [Fact]
    public async Task A_run_that_still_waits_is_left_parked_by_the_sweep()
    {
        await using var host = await ScriptedHost.CreateAsync();
        await using var rig = new DurableRig(await BackendAsync());
        var stepper = new ScriptedRunStepper();
        var worker = await rig.StartAsync("worker", host.Process(stepper));
        var run = await ScriptedHost.StartAsync(worker, stepper, Ct, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        await ScriptedHost.StateAsync(worker.Host, run, s => s.Status == RunStatus.WaitingForApproval, Ct);

        // Five of the rig's sweep intervals (200 ms).
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        (await worker.Host.GetStateAsync(ScriptedHost.Tenant, run, Ct))!.Status.Should().Be(RunStatus.WaitingForApproval);
        stepper.Advances(run).Should().ContainSingle();
    }

    // A process whose instance store drops every transition out of a park, as one that died just after storing a decision or an answer would.
    // It starts runs and executes none, so that its own run host does not claim the run it decided.
    private static void LosesItsWakes(DurableProcessOptions options)
    {
        options.Role = RunHostRole.Starter;
        options.Workflow = host => host.ConfigureServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IInstanceStore) && !d.IsKeyedService);
            services.RemoveAll<IInstanceStore>();
            services.AddSingleton(sp => WakeDroppingStore.Create((IInstanceStore)(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!))));
        });
    }
}

/// <summary>An instance store that refuses every transition from a park to <see cref="InstanceStatus.Dispatchable"/>, and passes the rest on.</summary>
public class WakeDroppingStore : DispatchProxy
{
    private IInstanceStore _inner = null!;

    public static IInstanceStore Create(IInstanceStore inner)
    {
        var proxy = Create<IInstanceStore, WakeDroppingStore>();
        ((WakeDroppingStore)(object)proxy)._inner = inner;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        if (targetMethod.Name == nameof(IInstanceStore.TryTransitionAsync) && args is [_, InstanceStatus from, InstanceStatus.Dispatchable, ..]
            && from is InstanceStatus.AwaitingApproval or InstanceStatus.AwaitingInput)
        {
            return ValueTask.FromResult(false);
        }

        try
        {
            return targetMethod.Invoke(_inner, args);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}

/// <summary>A lost wake, on the in-memory stores.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryLostWakeTests : LostWakeCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}

/// <summary>A lost wake, on PostgreSQL.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlLostWakeTests(PostgresServer server) : LostWakeCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}

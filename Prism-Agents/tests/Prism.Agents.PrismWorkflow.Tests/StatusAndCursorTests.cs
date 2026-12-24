using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.2: the table of design 08, section 3.5.</summary>
[Trait("Category", "Unit")]
public sealed class RunStatusMappingTests
{
    [Theory]
    [InlineData(InstanceStatus.Pending, RunStatus.Pending)]
    [InlineData(InstanceStatus.Dispatchable, RunStatus.Pending)]
    [InlineData(InstanceStatus.RetryScheduled, RunStatus.Pending)]
    [InlineData(InstanceStatus.Running, RunStatus.Running)]
    [InlineData(InstanceStatus.AwaitingApproval, RunStatus.WaitingForApproval)]
    [InlineData(InstanceStatus.AwaitingInput, RunStatus.WaitingForInput)]
    [InlineData(InstanceStatus.Suspended, RunStatus.Suspended)]
    [InlineData(InstanceStatus.Completed, RunStatus.Completed)]
    [InlineData(InstanceStatus.DeadStopped, RunStatus.Failed)]
    [InlineData(InstanceStatus.Failed, RunStatus.Failed)]
    [InlineData(InstanceStatus.Cancelled, RunStatus.Cancelled)]
    public void Each_instance_status_maps_to_the_status_a_caller_sees(InstanceStatus status, RunStatus expected)
    {
        RunStatusMapper.Status(status, out var unknown).Should().Be(expected);
        unknown.Should().BeFalse();
    }

    [Fact]
    public void An_unknown_instance_status_maps_to_a_safe_value_and_says_so()
    {
        RunStatusMapper.Status((InstanceStatus)99, out var unknown).Should().Be(RunStatus.Running);
        unknown.Should().BeTrue();
    }

    [Theory]
    [InlineData(InstanceStatus.DeadStopped, "WorkflowVersionUnavailable", RunEndReason.AgentVersionUnavailable, "agent.version_unavailable")]
    [InlineData(InstanceStatus.DeadStopped, "ApprovalExpired", RunEndReason.ApprovalExpired, "approval.expired")]
    [InlineData(InstanceStatus.DeadStopped, "anything else", RunEndReason.HostFailed, "host.retries_exhausted")]
    [InlineData(InstanceStatus.Failed, "attempts", RunEndReason.HostFailed, "host.retries_exhausted")]
    [InlineData(InstanceStatus.Cancelled, null, RunEndReason.Cancelled, "run.cancelled")]
    public void An_end_that_Prism_AI_Workflow_decided_maps_to_its_end_reason(InstanceStatus status, string? reason, RunEndReason expected, string code)
    {
        var end = RunStatusMapper.End(status, reason)!;
        end.Reason.Should().Be(expected);
        end.Error!.Code.Should().Be(code);
    }

    [Theory]
    [InlineData(InstanceStatus.Completed)]
    [InlineData(InstanceStatus.Running)]
    [InlineData(InstanceStatus.AwaitingApproval)]
    public void A_completed_or_live_instance_has_no_end_of_the_hosts(InstanceStatus status) => RunStatusMapper.End(status, null).Should().BeNull();
}

/// <summary>WP-4.2: the cursor's format (design 08, section 3.4; STA-5, STA-9).</summary>
[Trait("Category", "Unit")]
public sealed class FormatVersionTests
{
    private static readonly RunCursor Cursor = new(new RunId("run-1"), new TenantId("tenant-wf"), 3, RunCursor.CurrentFormatVersion);

    [Fact]
    public void A_cursor_of_the_previous_format_is_upgraded()
    {
        var format = new RunCursorFormat([new ZeroToOne()]);

        format.Read(Cursor with { FormatVersion = 0, Step = 2 }).Should().Be(Cursor);
        format.Read(Cursor).Should().BeSameAs(Cursor, "a cursor of this release's format is read as it is");
    }

    [Fact]
    public void A_cursor_of_a_newer_format_is_refused_with_the_versions_named()
    {
        var format = new RunCursorFormat([]);

        var newer = () => format.Read(Cursor with { FormatVersion = RunCursor.CurrentFormatVersion + 1 });
        var older = () => format.Read(Cursor with { FormatVersion = 0 });
        var wrong = () => new RunCursorFormat([new Broken()]).Read(Cursor with { FormatVersion = 0 });

        newer.Should().Throw<AgentException>().Where(e => e.Error.Code == AgentErrorCodes.CheckpointUnsupported && e.Message.Contains("format 2") && e.Message.Contains("format 1"));
        older.Should().Throw<AgentException>().Where(e => e.Error.Code == AgentErrorCodes.CheckpointUnsupported && e.Message.Contains("no upgrader"));
        wrong.Should().Throw<AgentException>().Where(e => e.Error.Code == AgentErrorCodes.CheckpointUnsupported);
    }

    [Fact]
    public void A_checkpoint_written_by_this_version_is_readable_from_the_committed_sample()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "checkpoint-format-1.json"));

        var signal = JsonSerializer.Deserialize<TurnSignal>(json, RunEventJson.Options)!;

        signal.Kind.Should().Be(TurnSignalKind.Advance);
        signal.Cursor.Step.Should().Be(3);
        new RunCursorFormat([]).Read(signal.Cursor).FormatVersion.Should().Be(RunCursor.CurrentFormatVersion);
        JsonSerializer.Serialize(signal with { Cursor = signal.Cursor }, RunEventJson.Options).Should().Contain("\"formatVersion\":1", "the format version is in every checkpoint");
    }

    [Fact]
    public async Task A_checkpoint_of_a_newer_format_ends_the_run_and_is_never_resumed()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper, o => o.Services += s => s.AddSingleton<IRunCursorUpgrader>(new Newer()));
        var run = new RunId(Guid.NewGuid().ToString("N"));
        await Admission.CreateAsync(process.Services.GetRequiredService<Storage.IRunStore>(), Runs.Tenant, run, "scripted", "1", Runs.Ct);
        var launcher = process.Services.GetRequiredService<Prism.Workflows.Api.IInstanceLauncher>();
        await launcher.StartAsync("agent.scripted", "1", new Prism.Workflows.Api.StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new AgentRunContext(new RunCursor(run, Runs.Tenant, 0, RunCursor.CurrentFormatVersion + 1)), Prism.Workflows.Core.JsonOptions.Default),
            CorrelationId = run.ToString(),
            ClaimImmediately = true,
        }, Runs.Tenant.Value, run.ToString(), Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Failed);
        stepper.Advances(run).Should().BeEmpty("a cursor that cannot be read is never advanced");
        var record = await Runs.UntilAsync(() => process.Services.GetRequiredService<Storage.IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct).AsTask(), r => r!.IsTerminal);
        record!.Error!.Code.Should().Be(AgentErrorCodes.CheckpointUnsupported);
    }

    [Fact]
    public async Task A_cursor_that_names_another_run_than_its_instances_is_refused_and_that_run_is_left_alone()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var runs = process.Services.GetRequiredService<Storage.IRunStore>();
        var victim = new RunId(Guid.NewGuid().ToString("N"));
        var carrier = new RunId(Guid.NewGuid().ToString("N"));
        await Admission.CreateAsync(runs, Runs.Tenant, victim, "scripted", "1", Runs.Ct);
        await Admission.CreateAsync(runs, Runs.Tenant, carrier, "scripted", "1", Runs.Ct);

        // An instance started for one run whose checkpoint carries the cursor of another (T12; WP-9.4, finding R-8).
        await process.Services.GetRequiredService<Prism.Workflows.Api.IInstanceLauncher>().StartAsync("agent.scripted", "1", new Prism.Workflows.Api.StartInstanceRequest
        {
            Context = JsonSerializer.SerializeToElement(new AgentRunContext(RunCursor.Start(Runs.Tenant, victim)), Prism.Workflows.Core.JsonOptions.Default),
            CorrelationId = carrier.ToString(),
            ClaimImmediately = true,
        }, Runs.Tenant.Value, carrier.ToString(), Runs.Ct);

        var instance = await Runs.UntilAsync(() => Runs.InstanceAsync(rig, carrier), i => i.Status.IsTerminal());
        instance.Status.Should().Be(InstanceStatus.DeadStopped, "the instance is dead-stopped, never retried");
        instance.TerminalReason.Should().Contain(AgentErrorCodes.CheckpointCorrupt);
        stepper.Advances(victim).Should().BeEmpty("the run the cursor names is never advanced by another's instance");
        (await runs.GetAsync(Runs.Tenant, victim, Runs.Ct))!.IsTerminal.Should().BeFalse("nothing is written to the run the cursor names");
    }

    private sealed class ZeroToOne : IRunCursorUpgrader
    {
        public int FromVersion => 0;

        public RunCursor Upgrade(RunCursor cursor) => cursor with { Step = cursor.Step + 1, FormatVersion = 1 };
    }

    private sealed class Broken : IRunCursorUpgrader
    {
        public int FromVersion => 0;

        public RunCursor Upgrade(RunCursor cursor) => cursor with { Run = new RunId("another"), FormatVersion = 1 };
    }

    private sealed class Newer : IRunCursorUpgrader
    {
        public int FromVersion => 7;

        public RunCursor Upgrade(RunCursor cursor) => cursor;
    }
}

/// <summary>WP-4.2: a duplicate start returns the first run (adds to WP-1.6); the statuses of WP-1.8 on this host.</summary>
[Trait("Category", "Component")]
public sealed class IdempotentStartTests
{
    [Fact]
    public async Task A_duplicate_correlation_identifier_returns_the_first_run()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.Wait("r1"), ScriptedAdvance.Finish());
        var first = await Runs.InstanceAsync(rig, run);

        var again = await process.Host.StartAsync(new RunHostStartRequest(run, Runs.Tenant, "scripted", "1", null, RunStartMode.Detached, null), Runs.Ct);

        again.Should().Be(new RunHostStart(true, first.InstanceId));
        (await process.Services.GetRequiredService<Storage.IRunStore>().GetAsync(Runs.Tenant, run, Runs.Ct))!.HostReference.Should().Be(first.InstanceId);
        var unknown = async () => await process.Host.StartAsync(new RunHostStartRequest(new RunId("never-admitted"), Runs.Tenant, "scripted", "1", null, RunStartMode.Detached, null), Runs.Ct);
        (await unknown.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);
    }

    [Fact]
    public async Task A_start_of_a_version_no_process_holds_is_refused_with_agent_version_unavailable()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = new RunId(Guid.NewGuid().ToString("N"));
        await Admission.CreateAsync(process.Services.GetRequiredService<Storage.IRunStore>(), Runs.Tenant, run, "unknown-agent", "9", Runs.Ct);

        var start = async () => await process.Host.StartAsync(new RunHostStartRequest(run, Runs.Tenant, "unknown-agent", "9", null, RunStartMode.Interactive, null), Runs.Ct);

        (await start.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.AgentVersionUnavailable);
    }
}

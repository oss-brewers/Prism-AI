using System.Diagnostics;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.3: every limit of an execution stops it and names itself in the result (design 10, section 4; SBX-6): the wall clock, memory,
/// processes, processor time, output, the work folder and the temporary folder; a fork bomb is contained and the sandbox runs again; the host
/// stays responsive while a sandbox spins.</summary>
[Trait("Category", "Integration")]
public sealed class SandboxLimitsTests(ContainerFixture fixture) : IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_wall_clock_stops_a_program_and_names_itself()
    {
        var execution = await fixture.RunAsync("while True:\n    pass", SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(2) }, ct: Ct);
        (execution.TimedOut, execution.ExitCode).Should().Be((true, 137));
        execution.LimitsReached.Should().Equal(nameof(SandboxLimits.WallClock));
    }

    [Fact]
    public async Task Memory_stops_a_program_and_names_itself()
    {
        var execution = await fixture.RunAsync("blocks = []\nwhile True:\n    blocks.append(bytearray(16 * 1024 * 1024))",
            SandboxLimits.Default with { MemoryBytes = 128L * 1024 * 1024, WallClock = TimeSpan.FromSeconds(30) }, ct: Ct);
        execution.ExitCode.Should().NotBe(0);
        execution.TimedOut.Should().BeFalse("the memory limit stops it first");
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.MemoryBytes));
        execution.SessionReset.Should().BeTrue("the interpreter that held the memory was killed");
    }

    [Fact]
    public async Task The_process_limit_stops_a_fork_bomb_names_itself_and_the_sandbox_runs_again()
    {
        var spec = ContainerFixture.Spec(limits: SandboxLimits.Default with { Processes = 24, WallClock = TimeSpan.FromSeconds(30) });
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            var clock = Stopwatch.StartNew();
            var bomb = await sandbox.ExecuteAsync(new SandboxRequest("python", """
                import os, time
                forked = refused = 0
                while forked + refused < 1000:
                    try:
                        if os.fork() == 0:
                            time.sleep(600)
                            os._exit(0)
                        forked += 1
                    except OSError:
                        refused += 1
                print('forked', forked, 'refused', refused)
                """), Ct);
            clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(60));
            bomb.LimitsReached.Should().Contain(nameof(SandboxLimits.Processes));
            bomb.SessionReset.Should().BeTrue("what the program forked is stopped with it");
            var after = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nprint(len([p for p in os.listdir('/proc') if p.isdigit()]))"), Ct);
            after.ExitCode.Should().Be(0, after.StandardError);
            int.Parse(after.StandardOutput.Trim(), System.Globalization.CultureInfo.InvariantCulture).Should().BeLessThan(8, "the forks were stopped");
            after.LimitsReached.Should().BeEmpty();
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Processor_time_stops_a_program_and_names_itself()
    {
        var execution = await fixture.RunAsync("while True:\n    pass", SandboxLimits.Default with { CpuTime = TimeSpan.FromSeconds(2), WallClock = TimeSpan.FromSeconds(30) }, ct: Ct);
        execution.TimedOut.Should().BeFalse("the processor-time limit stops it first");
        execution.ExitCode.Should().Be(152);
        execution.LimitsReached.Should().Contain(nameof(SandboxLimits.CpuTime));
    }

    [Fact]
    public async Task Output_is_cut_at_its_limit_and_names_itself()
    {
        var execution = await fixture.RunAsync("import sys\nsys.stdout.write('x' * 100000)", SandboxLimits.Default with { OutputBytes = 1024 }, ct: Ct);
        (execution.OutputTruncated, execution.StandardOutput.Length).Should().Be((true, 1024));
        execution.LimitsReached.Should().Equal(nameof(SandboxLimits.OutputBytes));
    }

    [Fact]
    public async Task The_work_folder_and_the_temporary_folder_are_limits_that_name_themselves()
    {
        var work = await fixture.RunAsync("open('big.bin', 'wb').write(b'x' * (2 * 1024 * 1024))", SandboxLimits.Default with { WorkDiskBytes = 1024 * 1024 }, ct: Ct);
        work.ExitCode.Should().NotBe(0);
        work.StandardError.Should().Contain("File too large");
        work.LimitsReached.Should().Contain(nameof(SandboxLimits.WorkDiskBytes));
        var temp = await fixture.RunAsync("open('/tmp/big.bin', 'wb').write(b'x' * (2 * 1024 * 1024))", SandboxLimits.Default with { TempDiskBytes = 1024 * 1024 }, ct: Ct);
        temp.ExitCode.Should().NotBe(0);
        temp.StandardError.Should().Contain("No space left");
        temp.LimitsReached.Should().Contain(nameof(SandboxLimits.TempDiskBytes));
    }

    [Fact]
    public async Task A_program_within_every_limit_names_none()
    {
        var execution = await fixture.RunAsync("print(sum(range(1000)))", SandboxLimits.Default, ct: Ct);
        (execution.ExitCode, execution.StandardOutput.Trim()).Should().Be((0, "499500"));
        execution.LimitsReached.Should().BeEmpty();
    }

    [Fact]
    public async Task The_host_stays_responsive_while_a_sandbox_spins_at_its_limits()
    {
        var spinning = fixture.RunAsync("import os\nfor _ in range(4):\n    os.fork()\nwhile True:\n    pass",
            SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(20), Processors = 1 }, ct: Ct);
        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        var clock = Stopwatch.StartNew();
        (await fixture.Provider.CheckHealthAsync(Ct)).Healthy.Should().BeTrue();
        var other = await fixture.RunAsync("print('still served')", SandboxLimits.Default, ct: Ct);
        other.StandardOutput.Trim().Should().Be("still served");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15), "a sandbox at its processor limit does not starve the host or another sandbox");
        (await spinning).TimedOut.Should().BeTrue();
    }
}

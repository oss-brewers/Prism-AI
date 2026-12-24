using System.Text.Json;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.3: a session's sandbox on the container provider (design 10, section 3; SBX-4): what a program defines the next one reads, in
/// Python and in JavaScript, within one acquisition and across the acquisitions of the session; a file written persists; the idle limit, the
/// end of the session and the nearing of the container's expiry remove the sandbox, and the next acquisition is new; another session, and the
/// same session on another host, get another sandbox; a restart at the time limit, or an interpreter that ends, loses the state and says so,
/// and keeps the files.</summary>
[Trait("Category", "Integration")]
public sealed class SandboxSessionTests(ContainerFixture fixture) : IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_variable_set_in_one_execution_is_read_in_the_next_and_in_the_next_acquisition_of_the_session()
    {
        var spec = ContainerFixture.Spec();
        try
        {
            await using (var first = await fixture.Provider.AcquireAsync(spec, Ct))
            {
                first.IsNew.Should().BeTrue();
                (await first.ExecuteAsync(new SandboxRequest("python", "import statistics\ndata = [3, 1, 4, 1, 5]\nprint('loaded')"), Ct)).ExitCode.Should().Be(0);
                var next = await first.ExecuteAsync(new SandboxRequest("python", "print(statistics.mean(data))"), Ct);
                (next.ExitCode, next.StandardOutput.Trim(), next.SessionReset).Should().Be((0, "2.8", false), next.StandardError);
            }

            await using var again = await fixture.Provider.AcquireAsync(spec, Ct);
            again.IsNew.Should().BeFalse("the session's sandbox is kept between tool calls");
            again.Id.Should().Be(ContainerFixture.Of(again).Id);
            var later = await again.ExecuteAsync(new SandboxRequest("python", "def main():\n    return {'n': len(data)}"), Ct);
            later.Result!.Value.GetProperty("n").GetInt32().Should().Be(5);
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task JavaScript_keeps_its_variables_and_functions_between_executions()
    {
        var spec = ContainerFixture.Spec(language: "javascript");
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            (await sandbox.ExecuteAsync(new SandboxRequest("javascript", "var total = 40; function add(n) { total += n; return total; }"), Ct)).ExitCode.Should().Be(0);
            var next = await sandbox.ExecuteAsync(new SandboxRequest("javascript", "console.log(add(2));"), Ct);
            (next.ExitCode, next.StandardOutput.Trim()).Should().Be((0, "42"), next.StandardError);
            var result = await sandbox.ExecuteAsync(new SandboxRequest("javascript", "function main(inputs) { return { total, x: inputs.x }; }")
            {
                Inputs = new Dictionary<string, JsonElement> { ["x"] = JsonElement.Parse("7") },
            }, Ct);
            (result.Result!.Value.GetProperty("total").GetInt32(), result.Result.Value.GetProperty("x").GetInt32()).Should().Be((42, 7));
            (await sandbox.ExecuteAsync(new SandboxRequest("javascript", "console.log('no main this time')"), Ct)).Result.Should().BeNull("main of an earlier program is not called again");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_file_written_persists_across_acquisitions_and_another_session_does_not_see_it()
    {
        var spec = ContainerFixture.Spec();
        var other = ContainerFixture.Spec(spec.Tenant);
        try
        {
            await using (var first = await fixture.Provider.AcquireAsync(spec, Ct))
            {
                await first.ExecuteAsync(new SandboxRequest("python", "open('notes.txt', 'w').write('kept')"), Ct);
            }

            await using (var again = await fixture.Provider.AcquireAsync(spec, Ct))
            {
                (await again.ExecuteAsync(new SandboxRequest("python", "print(open('notes.txt').read())"), Ct)).StandardOutput.Trim().Should().Be("kept");
            }

            await using var another = await fixture.Provider.AcquireAsync(other, Ct);
            another.IsNew.Should().BeTrue("another run's session gets another sandbox");
            (await another.ListOutputAsync(Ct)).Should().BeEmpty();
            (await another.ExecuteAsync(new SandboxRequest("python", "print('data' in dir())"), Ct)).StandardOutput.Trim().Should().Be("False");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
            await fixture.Provider.EndSessionAsync(other.Tenant, other.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task The_idle_limit_ends_the_session_and_removes_its_sandbox()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0 }, clock);
        var spec = ContainerFixture.Spec() with { IdleLimit = TimeSpan.FromMinutes(2) };
        string id;
        await using (var sandbox = await provider.AcquireAsync(spec, Ct))
        {
            id = sandbox.Id;
            await sandbox.ExecuteAsync(new SandboxRequest("python", "x = 1"), Ct);
        }

        // Advancing the clock fires the provider's reaper; waiting for it, and reaping again, settles what it did.
        clock.Advance(TimeSpan.FromMinutes(1));
        await provider.ReapAsync(wait: true);
        (await Engine.ContainerExistsAsync(id)).Should().BeTrue("the sandbox has been idle for less than its limit");
        clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));
        await provider.ReapAsync(wait: true);
        (await Engine.ContainerExistsAsync(id)).Should().BeFalse("the idle limit removed it with its files");
        provider.SessionCount.Should().Be(0);
        await using var after = await provider.AcquireAsync(spec, Ct);
        (after.IsNew, after.Id == id).Should().Be((true, false));
        await provider.EndSessionAsync(spec.Tenant, spec.Session, Ct);
    }

    [Fact]
    public async Task A_sandbox_near_the_expiry_of_its_container_is_replaced_and_one_in_use_is_kept_until_it_is_given_back()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0, MaxAge = TimeSpan.FromMinutes(10) }, clock);
        var spec = ContainerFixture.Spec() with { IdleLimit = TimeSpan.FromHours(1) };
        var first = await provider.AcquireAsync(spec, Ct);
        clock.Advance(TimeSpan.FromMinutes(9));
        (await provider.ReapAsync(wait: true)).Should().Be(0, "a sandbox in use is never removed");
        (await Engine.ContainerExistsAsync(first.Id)).Should().BeTrue();
        await first.DisposeAsync();
        await using var second = await provider.AcquireAsync(spec, Ct);
        second.IsNew.Should().BeTrue("a sandbox too near its expiry for an execution to finish is not leased again");
        second.Id.Should().NotBe(first.Id);
        (await Engine.ContainerExistsAsync(first.Id)).Should().BeFalse();
        await provider.EndSessionAsync(spec.Tenant, spec.Session, Ct);
    }

    [Fact]
    public async Task Ending_a_session_while_its_sandbox_is_in_use_removes_it_when_it_is_given_back()
    {
        var spec = ContainerFixture.Spec();
        var lease = await fixture.Provider.AcquireAsync(spec, Ct);
        (await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, Ct)).Should().BeTrue();
        (await lease.ExecuteAsync(new SandboxRequest("python", "print('still running')"), Ct)).StandardOutput.Should().Contain("still running");
        await lease.DisposeAsync();
        (await Engine.ContainerExistsAsync(lease.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task After_a_resume_on_another_host_the_session_gets_a_new_sandbox()
    {
        await using var elsewhere = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0 });
        var spec = ContainerFixture.Spec();
        try
        {
            await using (var here = await fixture.Provider.AcquireAsync(spec, Ct))
            {
                await here.ExecuteAsync(new SandboxRequest("python", "x = 1\nopen('f.txt', 'w').write('here')"), Ct);
            }

            await using var there = await elsewhere.AcquireAsync(spec, Ct);
            there.IsNew.Should().BeTrue("a sandbox lives on the host that made it; the model is told of the reset by the session manager");
            (await there.ListOutputAsync(Ct)).Should().BeEmpty();
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
            await elsewhere.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_restart_at_the_time_limit_loses_the_state_says_so_and_keeps_the_files()
    {
        var spec = ContainerFixture.Spec();
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            await sandbox.ExecuteAsync(new SandboxRequest("python", "x = 41\nopen('kept.txt', 'w').write('kept')"), Ct);
            var stopped = await sandbox.ExecuteAsync(new SandboxRequest("python", "while True:\n    pass") { TimeLimit = TimeSpan.FromSeconds(1) }, Ct);
            (stopped.TimedOut, stopped.SessionReset).Should().Be((true, true));
            var after = await sandbox.ExecuteAsync(new SandboxRequest("python", "print('x' in dir(), open('kept.txt').read())"), Ct);
            (after.StandardOutput.Trim(), after.SessionReset).Should().Be(("False kept", false), "the loss was reported once, by the execution that caused it");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task An_interpreter_that_ends_is_reported_and_the_next_program_runs_in_a_new_one()
    {
        var spec = ContainerFixture.Spec();
        try
        {
            await using var sandbox = await fixture.Provider.AcquireAsync(spec, Ct);
            await sandbox.ExecuteAsync(new SandboxRequest("python", "x = 1"), Ct);
            var ended = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nos._exit(9)"), Ct);
            (ended.ExitCode, ended.SessionReset).Should().Be((137, true));
            ended.StandardError.Should().Contain("interpreter of the sandbox ended");
            var next = await sandbox.ExecuteAsync(new SandboxRequest("python", "print('x' in dir())"), Ct);
            (next.ExitCode, next.StandardOutput.Trim(), next.SessionReset).Should().Be((0, "False", false));
            var forked = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nif os.fork() == 0:\n    y = 'child'\nprint('forked')"), Ct);
            forked.StandardOutput.Should().Contain("forked");
            (await sandbox.ExecuteAsync(new SandboxRequest("python", "print('y' in dir())"), Ct)).StandardOutput.Trim().Should().Be("False",
                "a forked child ends with its program and never serves a later one");
        }
        finally
        {
            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }
}

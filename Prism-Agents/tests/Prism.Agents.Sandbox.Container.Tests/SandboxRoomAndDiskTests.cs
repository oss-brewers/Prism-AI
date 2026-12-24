using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-9.4, R-12 and R-13, on the machine's engine: the provider holds at most its room of sandboxes, for each tenant and in all; the
/// session unused the longest gives way, the tenant's own first, and when every sandbox of the room is in use an acquisition is refused as busy
/// before anything is made. The disk watch ends the session of a sandbox whose work folder a process that outlived its execution filled: the
/// process is stopped, the lease runs nothing more, and the sandbox goes with its files when the lease is given back.</summary>
[Trait("Category", "Integration")]
public sealed class SandboxRoomAndDiskTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_full_room_gives_way_with_the_session_unused_the_longest_and_refuses_when_every_sandbox_is_in_use()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = new ContainerSandboxProvider(new ContainerSandboxOptions
        {
            WarmPool = 0,
            MaxSandboxes = 3,
            MaxSandboxesPerTenant = 2,
            Runtime = ContainerFixture.MatrixRuntime,
            Endpoint = ContainerFixture.MatrixEngine,
        }, clock);
        var a = TenantId.Parse("room-a");
        var (a1, a2, a3, a4, a5) = (Spec(a), Spec(a), Spec(a), Spec(a), Spec(a));
        string first, second;
        await using (var lease = await provider.AcquireAsync(a1, Ct))
        {
            first = lease.Id;
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        await using (var lease = await provider.AcquireAsync(a2, Ct))
        {
            second = lease.Id;
        }

        clock.Advance(TimeSpan.FromSeconds(1));
        var third = await provider.AcquireAsync(a3, Ct);
        (await Engine.ContainerExistsAsync(first)).Should().BeFalse("the tenant's session unused the longest gave way to its third");
        (await Engine.ContainerExistsAsync(second)).Should().BeTrue();
        var fourth = await provider.AcquireAsync(a4, Ct);
        (await Engine.ContainerExistsAsync(second)).Should().BeFalse("the tenant's idle session gave way to its fourth");
        provider.LiveCount.Should().Be(2);

        var beyond = async () => await provider.AcquireAsync(a5, Ct);
        (await beyond.Should().ThrowAsync<ThrottledPortException>()).Which.Message.Should().Contain("MaxSandboxesPerTenant = 2").And.Contain("room-a");
        provider.LiveCount.Should().Be(2, "the refusal made nothing");

        var b = Spec(TenantId.Parse("room-b"));
        var other = await provider.AcquireAsync(b, Ct);
        var c = Spec(TenantId.Parse("room-c"));
        var full = async () => await provider.AcquireAsync(c, Ct);
        (await full.Should().ThrowAsync<ThrottledPortException>()).Which.Message.Should().Contain("MaxSandboxes = 3");

        await other.DisposeAsync();
        await using (var lease = await provider.AcquireAsync(c, Ct))
        {
            lease.IsNew.Should().BeTrue();
            (await Engine.ContainerExistsAsync(other.Id)).Should().BeFalse("another tenant's idle session gives way when the provider's room is full");
        }

        await third.DisposeAsync();
        await fourth.DisposeAsync();
        foreach (var spec in new[] { a1, a2, a3, a4, b, c })
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_process_that_outlives_its_execution_and_fills_the_work_folder_ends_the_session()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = new ContainerSandboxProvider(new ContainerSandboxOptions
        {
            WarmPool = 0,
            Runtime = ContainerFixture.MatrixRuntime,
            Endpoint = ContainerFixture.MatrixEngine,
        }, clock);
        var spec = ContainerFixture.Spec(limits: SandboxLimits.Default with { WorkDiskBytes = 8L * 1024 * 1024 });
        var lease = await provider.AcquireAsync(spec, Ct);
        try
        {
            (await provider.ReapAsync(wait: true, watch: true)).Should().Be(0, "an empty work folder is far from its size");

            // Each file is below the file-size limit; the process outlives the execution, which ends at once within every limit.
            var started = await lease.ExecuteAsync(new SandboxRequest("python", """
                import subprocess, sys
                writer = "import time\nfor i in range(64):\n    open('f%d.bin' % i, 'wb').write(b'\\1' * 1048576)\n    time.sleep(0.05)\ntime.sleep(600)"
                subprocess.Popen([sys.executable, '-c', writer], start_new_session=True, stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                print('started')
                """), Ct);
            (started.ExitCode, started.StandardOutput.Trim()).Should().Be((0, "started"), started.StandardError);

            // The watch runs on the provider's timer; the test runs it itself until the writer has filled the folder (real time: the engine's).
            var ended = 0;
            for (var attempt = 0; attempt < 60 && ended == 0; attempt++)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), TimeProvider.System, Ct);
                ended = await provider.ReapAsync(wait: true, watch: true);
            }

            ended.Should().Be(1, "the watch found the work folder at its size and ended the session");
            provider.SessionCount.Should().Be(0);
            var again = async () => await lease.ExecuteAsync(new SandboxRequest("python", "print('more')"), Ct);
            (await again.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain(nameof(SandboxLimits.WorkDiskBytes));
            (await Engine.ContainerExistsAsync(lease.Id)).Should().BeTrue("a sandbox in use is removed when its lease is given back");
        }
        finally
        {
            await lease.DisposeAsync();
        }

        (await Engine.ContainerExistsAsync(lease.Id)).Should().BeFalse("the sandbox went with its files");
        await using var next = await provider.AcquireAsync(spec, Ct);
        next.IsNew.Should().BeTrue("the session's next acquisition gets a new sandbox");
        (await next.ListOutputAsync(Ct)).Should().BeEmpty();
        await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
    }

    private static SandboxSpec Spec(TenantId tenant) => ContainerFixture.Spec(tenant);
}

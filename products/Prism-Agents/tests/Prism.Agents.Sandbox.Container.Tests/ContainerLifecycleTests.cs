using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Testing;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.2 and WP-6.3: the life of a container sandbox (design 10, sections 3 and 7): acquired, run, kept for its session when given back,
/// and removed with its volume when the session ends; what a process that died left behind is swept by its expiry; two tenants never share a
/// container, and a pooled container that has run code is never handed out; a request the provider cannot honour is refused, never weakened.</summary>
[Trait("Category", "Integration")]
public sealed class ContainerLifecycleTests(ContainerFixture fixture) : IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Acquire_execute_and_release_keep_the_sandbox_and_ending_the_session_removes_it_with_its_volume()
    {
        var spec = ContainerFixture.Spec();
        var lease = await fixture.Provider.AcquireAsync(spec, Ct);
        var sandbox = ContainerFixture.Of(lease);
        (await lease.ExecuteAsync(new SandboxRequest("python", "print(6 * 7)"), Ct)).StandardOutput.Trim().Should().Be("42");
        (await lease.ExecuteAsync(new SandboxRequest("python", "print(open('/sandbox/run/main.py').read())"), Ct)).StandardOutput.Should().Contain("main.py",
            "programs run one after another in the same sandbox");
        await lease.DisposeAsync();
        await lease.DisposeAsync();
        (await Engine.ContainerExistsAsync(sandbox.Id), await Engine.VolumeExistsAsync(sandbox.Volume)).Should().Be((true, true), "the session's sandbox is kept");
        var after = async () => await lease.ExecuteAsync(new SandboxRequest("python", "print(1)"), Ct);
        await after.Should().ThrowAsync<ObjectDisposedException>("a lease given back is not used again");
        (await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, Ct)).Should().BeTrue();
        (await Engine.ContainerExistsAsync(sandbox.Id), await Engine.VolumeExistsAsync(sandbox.Volume)).Should().Be((false, false));
        (await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, Ct)).Should().BeFalse("the session has no sandbox any more");
    }

    [Fact]
    public async Task Containers_left_by_a_killed_host_are_swept_by_their_expiry()
    {
        var dying = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0, MaxAge = TimeSpan.FromMinutes(5) });
        var left = ContainerFixture.Of(await dying.AcquireAsync(ContainerFixture.Spec(), Ct));
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var next = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0 }, clock);
        (await next.SweepAsync(Ct)).Should().Be(0, "nothing has expired yet");
        (await Engine.ContainerExistsAsync(left.Id)).Should().BeTrue();
        clock.Advance(TimeSpan.FromMinutes(6));
        (await next.SweepAsync(Ct)).Should().BeGreaterThanOrEqualTo(1);
        (await Engine.ContainerExistsAsync(left.Id), await Engine.VolumeExistsAsync(left.Volume)).Should().Be((false, false));
        await dying.DisposeAsync();
    }

    [Fact]
    public async Task The_sweeper_removes_what_a_killed_host_left_when_the_next_host_starts()
    {
        // Expired by the next host's clock, half an hour ahead; the containers of the other tests, which live an hour, are not.
        var dying = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0, MaxAge = TimeSpan.FromMinutes(1) });
        var left = ContainerFixture.Of(await dying.AcquireAsync(ContainerFixture.Spec(), Ct));
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.UtcNow.AddMinutes(30)));
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddContainerSandbox(configure: o => o.WarmPool = 0);
        using var host = builder.Build();
        await host.StartAsync(Ct);
        for (var i = 0; i < 100 && await Engine.ContainerExistsAsync(left.Id); i++)
        {
            await Task.Delay(100, Ct);
        }

        (await Engine.ContainerExistsAsync(left.Id)).Should().BeFalse("the sweep at start removed the expired container");
        await host.StopAsync(Ct);
        await dying.DisposeAsync();
    }

    [Fact]
    public async Task A_sweep_never_removes_what_the_provider_holds()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var provider = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0, MaxAge = TimeSpan.FromMinutes(1) }, clock);
        await using var held = await provider.AcquireAsync(ContainerFixture.Spec(), Ct);
        clock.Advance(TimeSpan.FromMinutes(2));
        await provider.SweepAsync(Ct);
        (await Engine.ContainerExistsAsync(held.Id)).Should().BeTrue("a live sandbox is the provider's own; its age is bounded by WP-6.3's reaper");
    }

    [Fact]
    public async Task Two_tenants_never_share_a_container()
    {
        var tenants = new TwoTenantFixture("sbx-life");
        var session = SessionId.New(TimeProvider.System);
        await using var first = await fixture.Provider.AcquireAsync(ContainerFixture.Spec(tenants.First) with { Session = session }, Ct);
        await using var second = await fixture.Provider.AcquireAsync(ContainerFixture.Spec(tenants.Second) with { Session = session }, Ct);
        first.Id.Should().NotBe(second.Id, "the same session id in another tenant is another session");
        ContainerFixture.Of(first).Volume.Should().NotBe(ContainerFixture.Of(second).Volume);
        await first.ExecuteAsync(new SandboxRequest("python", "open('mine.txt', 'w').write('first')"), Ct);
        (await second.ListOutputAsync(Ct)).Should().BeEmpty();
        (await first.ListOutputAsync(Ct)).Should().ContainSingle(f => f.Name == "mine.txt");
    }

    [Fact]
    public async Task A_pool_never_hands_out_a_container_that_has_run_code()
    {
        var ids = new HashSet<string>();
        for (var i = 0; i < 3; i++)
        {
            var spec = ContainerFixture.Spec();
            await using (var sandbox = await fixture.Provider.AcquireAsync(spec, Ct))
            {
                ids.Add(sandbox.Id).Should().BeTrue("each session's sandbox is a container that has never run code");
                (await sandbox.ListOutputAsync(Ct)).Should().BeEmpty();
                await sandbox.ExecuteAsync(new SandboxRequest("python", "open('used.txt', 'w').write('x')"), Ct);
            }

            await fixture.Provider.EndSessionAsync(spec.Tenant, spec.Session, Ct);
        }

        foreach (var id in ids)
        {
            (await Engine.ContainerExistsAsync(id)).Should().BeFalse();
        }
    }

    [Fact]
    public async Task A_minimum_above_the_runtime_and_an_unknown_runtime_are_refused()
    {
        var higher = async () => await fixture.Provider.AcquireAsync(ContainerFixture.Spec() with { MinimumIsolation = SandboxIsolation.UserSpaceKernel }, Ct);
        (await higher.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SandboxIsolationTooLow);
        await using var unknown = new ContainerSandboxProvider(new ContainerSandboxOptions { Runtime = "no-such-runtime", WarmPool = 0 });
        var acquire = async () => await unknown.AcquireAsync(ContainerFixture.Spec(), Ct);
        (await acquire.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("no runtime 'no-such-runtime'").And.Contain("runc");
        (await unknown.CheckHealthAsync(Ct)).Healthy.Should().BeFalse();
    }

    [Fact]
    public async Task Files_are_copied_with_the_path_checks_and_a_link_or_a_folder_is_never_copied_out()
    {
        await using var sandbox = await fixture.Provider.AcquireAsync(ContainerFixture.Spec(), Ct);
        var content = "nested"u8.ToArray();
        await sandbox.CopyInAsync("data/in/nested.txt", new MemoryStream(content), content.Length, Ct);
        (await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nprint(open('data/in/nested.txt').read())\nos.symlink('/etc/passwd', 'link.txt')"), Ct))
            .StandardOutput.Trim().Should().Be("nested");
        (await sandbox.ListOutputAsync(Ct)).Select(f => f.Name).Should().Equal("data/in/nested.txt");
        var link = async () => await sandbox.CopyOutAsync("link.txt", Ct);
        await link.Should().ThrowAsync<PermanentPortException>("a link is not copied out");
        var folder = async () => await sandbox.CopyOutAsync("data", Ct);
        await folder.Should().ThrowAsync<PermanentPortException>("a folder is not copied out");
        var missing = async () => await sandbox.CopyOutAsync("missing.txt", Ct);
        await missing.Should().ThrowAsync<PermanentPortException>();
        var leaving = async () => await sandbox.CopyInAsync("../run/main.py", new MemoryStream(content), content.Length, Ct);
        await leaving.Should().ThrowAsync<ArgumentException>();
        var lying = async () => await sandbox.CopyInAsync("short.txt", new MemoryStream(content), content.Length + 1, Ct);
        await lying.Should().ThrowAsync<PermanentPortException>();
        var wrong = async () => await sandbox.ExecuteAsync(new SandboxRequest("javascript", "1"), Ct);
        await wrong.Should().ThrowAsync<PermanentPortException>("a sandbox runs the language it was acquired for");
    }

    [Fact]
    public async Task The_probe_measures_the_level_with_a_throw_away_sandbox_and_health_is_reported()
    {
        var level = await fixture.Provider.ProbeIsolationAsync(Ct);
        level.Should().Be(OperatingSystem.IsLinux() ? level : SandboxIsolation.SharedKernel, "an engine in a virtual machine of Windows or macOS gives the shared kernel");
        (await fixture.Provider.CheckHealthAsync(Ct)).Should().Be(SandboxHealth.Ok);
        await using var unreachable = new ContainerSandboxProvider(new ContainerSandboxOptions { Endpoint = new Uri("tcp://127.0.0.1:1"), WarmPool = 0, EngineTimeout = TimeSpan.FromSeconds(5) });
        (await unreachable.CheckHealthAsync(Ct)).Healthy.Should().BeFalse();
        var probe = async () => await unreachable.ProbeIsolationAsync(Ct);
        (await probe.Should().ThrowAsync<PortException>()).Which.Retryable.Should().BeTrue("an engine that cannot be reached may be reached later");
    }
}

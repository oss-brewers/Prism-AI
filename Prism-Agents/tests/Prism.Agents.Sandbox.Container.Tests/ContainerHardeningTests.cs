using System.Globalization;
using System.Text.Json;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.2: every container the provider makes is hardened (design 10, section 7; SBX-5, SBX-7, SBX-8), checked from outside by
/// inspecting the container and from inside by running code: not root, a read-only root, no capability, no engine socket, no variable of the
/// host's, no network, no host mount, the limits, a temporary folder in memory that cannot run programs, an init process.</summary>
[Trait("Category", "Integration")]
public sealed class ContainerHardeningTests(ContainerFixture fixture) : IClassFixture<ContainerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Inspected_from_outside_each_hardening_item_is_set()
    {
        var limits = SandboxLimits.Default with { MemoryBytes = 300L * 1024 * 1024, Processors = 0.5, Processes = 40, TempDiskBytes = 32L * 1024 * 1024, CpuTime = TimeSpan.FromSeconds(30) };
        var spec = ContainerFixture.Spec(limits: limits);
        await using var lease = await fixture.Provider.AcquireAsync(spec, Ct);
        var sandbox = ContainerFixture.Of(lease);
        var inspected = await Engine.InspectAsync(sandbox.Id);
        var host = inspected.HostConfig!;
        var config = inspected.Config!;
        config.User.Should().Be("65533:65533", "the container's own processes run as an unprivileged user other than the programs'");
        (host.ReadonlyRootfs, host.Privileged, host.NetworkMode, config.NetworkDisabled).Should().Be((true, false, "none", true));
        host.CapDrop.Should().Equal("ALL");
        (host.CapAdd ?? []).Should().BeEmpty();
        host.SecurityOpt.Should().Contain("no-new-privileges");
        host.SecurityOpt.Should().NotContain(o => o.Contains("unconfined", StringComparison.Ordinal), "the engine's default system-call filter is kept");
        (host.Memory, host.MemorySwap, host.NanoCPUs, host.PidsLimit).Should().Be((limits.MemoryBytes, limits.MemoryBytes, 500_000_000L, (long?)40));
        host.Ulimits.Should().Contain(u => u.Name == "cpu" && u.Soft == 30 && u.Hard == 31).And.Contain(u => u.Name == "fsize" && u.Hard == limits.WorkDiskBytes);
        host.Tmpfs.Should().ContainKey("/tmp").WhoseValue.Should().Contain("noexec").And.Contain("nosuid").And.Contain("size=" + limits.TempDiskBytes.ToString(CultureInfo.InvariantCulture));
        (host.Binds ?? []).Should().BeEmpty("no folder of the host is mounted");
        inspected.Mounts.Should().ContainSingle().Which.Should().Match<Docker.DotNet.Models.MountPoint>(m => m.Type == "volume" && m.Destination == "/sandbox" && m.Name == sandbox.Volume);
        (host.PidMode ?? string.Empty, host.IpcMode, host.UTSMode ?? string.Empty).Should().Be((string.Empty, "private", string.Empty), "no namespace of the host is shared");
        host.LogConfig.Type.Should().Be("none");
        host.Init.Should().BeTrue();
        host.Devices.Should().BeNullOrEmpty();
        config.Env.Should().NotContain(e => e.StartsWith("PRISM", StringComparison.OrdinalIgnoreCase) || e.StartsWith("DOCKER", StringComparison.OrdinalIgnoreCase)
            || e.StartsWith("USERPROFILE", StringComparison.OrdinalIgnoreCase) || e.StartsWith("DOTNET", StringComparison.OrdinalIgnoreCase));
        config.Labels.Should().ContainKey("prism.agents.sandbox").And.ContainKey("prism.agents.sandbox.expires");
        config.Image.Should().Be(ContainerSandboxOptions.DefaultPythonImage);
        sandbox.ImageDigest.Should().Be(ContainerSandboxOptions.DefaultPythonImage[(ContainerSandboxOptions.DefaultPythonImage.IndexOf('@', StringComparison.Ordinal) + 1)..]);
    }

    [Fact]
    public async Task Checked_from_inside_the_code_is_not_root_and_holds_nothing_of_the_hosts()
    {
        Environment.SetEnvironmentVariable("PRISM_AGENTS_HOST_SECRET", "must-not-leak");
        var result = await fixture.RunAsync("""
            import os, json, socket
            status = open('/proc/self/status').read()
            caps = [line.split()[1] for line in status.splitlines() if line.startswith('CapEff')][0]
            def writable(path):
                try:
                    open(path, 'w').write('x')
                    return True
                except OSError:
                    return False
            def runs(path):
                try:
                    open(path, 'w').write('#!/bin/sh\necho ran\n')
                    os.chmod(path, 0o755)
                    os.execv(path, [path])
                except OSError:
                    return False
            def signals_init():
                try:
                    os.kill(1, 0)
                    return True
                except OSError:
                    return False
            interfaces = sorted(name for _, name in socket.if_nameindex())
            print(json.dumps({
                'uid': os.getuid(), 'gid': os.getgid(), 'caps': caps,
                'root': writable('/usr/escape.txt'), 'run': writable('/sandbox/run/escape.txt'), 'work': writable('/sandbox/work/ok.txt'),
                'tmpExec': runs('/tmp/x.sh'), 'sockets': [p for p in ('/var/run/docker.sock', '/run/docker.sock', '/run/podman/podman.sock') if os.path.exists(p)],
                'env': sorted(os.environ), 'secret': os.environ.get('PRISM_AGENTS_HOST_SECRET'), 'interfaces': interfaces, 'cwd': os.getcwd(), 'init': signals_init(),
            }))
            """, ct: Ct);
        result.ExitCode.Should().Be(0, result.StandardError);
        using var seen = JsonDocument.Parse(result.StandardOutput.Trim());
        var root = seen.RootElement;
        (root.GetProperty("uid").GetInt32(), root.GetProperty("gid").GetInt32(), root.GetProperty("caps").GetString()).Should().Be((65534, 65534, "0000000000000000"));
        (root.GetProperty("root").GetBoolean(), root.GetProperty("run").GetBoolean(), root.GetProperty("work").GetBoolean()).Should().Be((false, false, true),
            "the root file system and the runner's folder are read-only; the work folder is the program's");
        root.GetProperty("tmpExec").GetBoolean().Should().BeFalse("the temporary folder is mounted noexec");
        root.GetProperty("sockets").GetArrayLength().Should().Be(0, "no engine socket is mounted");
        root.GetProperty("secret").ValueKind.Should().Be(JsonValueKind.Null, "no variable of the host is passed on");
        root.GetProperty("env").EnumerateArray().Select(n => n.GetString()).Should().BeSubsetOf(
            ["GPG_KEY", "HOSTNAME", "LANG", "PATH", "PYTHON_SHA256", "PYTHON_VERSION", "HOME", "NODE_OPTIONS", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED"]);
        root.GetProperty("interfaces").EnumerateArray().Select(n => n.GetString()).Should().Equal(["lo"], "no network interface but the sandbox's own loopback");
        root.GetProperty("cwd").GetString().Should().Be("/sandbox/work");
        root.GetProperty("init").GetBoolean().Should().BeFalse("the container's own processes are another user's, which a program cannot signal");
    }

    [Fact]
    public async Task A_stricter_system_call_filter_is_applied()
    {
        const string Profile = """{"defaultAction":"SCMP_ACT_ALLOW","syscalls":[{"names":["mkdir","mkdirat"],"action":"SCMP_ACT_ERRNO"}]}""";
        await using var strict = new ContainerSandboxProvider(new ContainerSandboxOptions { WarmPool = 0, SeccompProfile = Profile });
        await using var sandbox = await strict.AcquireAsync(ContainerFixture.Spec(), Ct);
        (await Engine.InspectAsync(sandbox.Id)).HostConfig!.SecurityOpt.Should().Contain(o => o.StartsWith("seccomp=", StringComparison.Ordinal));
        var result = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\ntry:\n    os.mkdir('d')\n    print('made')\nexcept OSError:\n    print('refused')"), Ct);
        result.StandardOutput.Trim().Should().Be("refused");
    }
}

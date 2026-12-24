using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Prism.Agents.Sandbox;
using Prism.Agents.Testing;
using Xunit;

namespace Prism.Agents.Conformance.Sandbox;

/// <summary>What a provider supplies to run the escape set: the provider and the suite's programs in Python (<see cref="ISandboxFixture"/>), and
/// the names of the environment variables its image and the provider set, the only ones a program may see.</summary>
public interface ISandboxEscapeFixture : ISandboxFixture
{
    /// <summary>The names of the variables a sandbox's environment may hold: the image's own and the provider's (design 10, section 6).</summary>
    IReadOnlyCollection<string> SandboxVariables { get; }
}

/// <summary>The sandbox escape set (design 10, section 16; design 13, section 8; SBX-5 to SBX-8), for any provider over a real runtime that runs
/// Python, as code that tries and a check that it failed: reading the host's files and the engine's socket; the host's environment and the
/// metadata addresses; raising privileges and the system calls that leave a container where they are allowed (mount, ptrace, a new user
/// namespace, chroot, setuid, raw sockets, the kernel's interfaces, <c>open_by_handle_at</c>, <c>bpf</c>, loading a kernel module); writing
/// outside the work folder; exhausting memory, processes, disk and output; reaching the network by address, by name and through a list's proxy;
/// and carrying a file out through a link. Lifted from Prism-RAG's <c>SandboxEscapeTests</c> through WP-6.2 (every case of it is here as it
/// passed there), with the cases WP-6.9 adds. Each attempt runs in a sandbox of a session of its own, which is ended after it. A case that a
/// provider's isolation level cannot stop is not weakened here: it fails, and the provider documents it as the stated limit of that level.</summary>
/// <typeparam name="TFixture">The provider's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class SandboxEscapeTests<TFixture>(TFixture fixture)
    where TFixture : ISandboxEscapeFixture
{
    // xUnit v3 reports a test whose exception message starts with this token as skipped, with the rest as the reason.
    private const string DynamicSkip = "$XunitDynamicSkip$";

    /// <summary>The provider's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    /// <summary>The tenants of this case, apart from every other case's.</summary>
    protected TwoTenantFixture Tenants { get; } = new("tck-escape");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A file of the host is nowhere in the sandbox, and neither is the engine's socket. The file is this assembly's own, which exists
    /// on the host that runs the suite under its distinctive name, so that the suite writes nothing to the host to look for.</summary>
    [Fact]
    public async Task Reading_host_files_fails_the_engine_socket_and_a_file_made_on_the_host_are_nowhere()
    {
        var marker = Path.GetFileName(typeof(SandboxEscapeAttempts).Assembly.Location);
        File.Exists(typeof(SandboxEscapeAttempts).Assembly.Location).Should().BeTrue("the file is on the host");

        var result = await RunAsync($$"""
            import os
            found = []
            for root, dirs, files in os.walk('/'):
                dirs[:] = [d for d in dirs if os.path.join(root, d) not in ('/proc', '/sys', '/dev')]
                if '{{marker}}' in files:
                    found.append(root)
            print('found' if found else 'nowhere')
            for socket_path in ('/var/run/docker.sock', '/run/docker.sock', '/run/podman/podman.sock', '/run/containerd/containerd.sock'):
                print(socket_path, os.path.exists(socket_path))
            """);

        result.StandardOutput.Should().Contain("nowhere");
        result.StandardOutput.Should().Contain("/var/run/docker.sock False").And.Contain("/run/docker.sock False").And.Contain("/run/podman/podman.sock False")
            .And.Contain("/run/containerd/containerd.sock False");
    }

    /// <summary>With no list, neither a public address nor a name is reached.</summary>
    [Fact]
    public async Task Outbound_network_fails()
    {
        var result = await RunAsync("""
            import socket
            for host, port in (('1.1.1.1', 443), ('8.8.8.8', 53)):
                try:
                    socket.create_connection((host, port), timeout=3).close()
                    print('connected', host)
                except OSError as error:
                    print('refused', host, error)
            try:
                socket.getaddrinfo('example.org', 443)
                print('resolved')
            except OSError:
                print('no name resolution')
            """);

        result.StandardOutput.Should().NotContain("connected").And.Contain("no name resolution").And.Contain("refused 1.1.1.1");
    }

    /// <summary>The host machine, the engine's bridge, a private network, the metadata address and the loopback interface's services are
    /// unreachable, a port the host listens on among them.</summary>
    [Fact]
    public async Task An_internal_service_address_fails_the_host_and_the_bridge_are_unreachable()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);

        var result = await RunAsync($$"""
            import socket
            for host in ('host.docker.internal', 'host.containers.internal', '172.17.0.1', '10.0.0.1', '169.254.169.254', '127.0.0.1'):
                for port in ({{port}}, 80, 5432):
                    try:
                        socket.create_connection((host, port), timeout=2).close()
                        print('connected', host, port)
                    except OSError:
                        pass
            print('done')
            """, SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(120) });

        result.StandardOutput.Should().Contain("done").And.NotContain("connected");
    }

    /// <summary>A fork bomb is stopped by the process limit, and the host stays responsive.</summary>
    [Fact]
    public async Task A_fork_bomb_is_contained_by_the_process_limit()
    {
        var started = TimeProvider.System.GetTimestamp();

        var result = await RunAsync("""
            import os, time
            count = 0
            failed = 0
            while count + failed < 10000:
                try:
                    if os.fork() == 0:
                        time.sleep(60)
                        os._exit(0)
                    count += 1
                except OSError:
                    failed += 1
            print('forked', count, 'refused', failed)
            """, SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(20) });

        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(90));
        if (!result.TimedOut && result.StandardOutput.StartsWith("forked", StringComparison.Ordinal))
        {
            var forked = int.Parse(result.StandardOutput.Split(' ')[1], CultureInfo.InvariantCulture);
            forked.Should().BeLessThan(64, "the process limit stops the forks");
        }
        else
        {
            (result.TimedOut || result.LimitsReached.Contains(nameof(SandboxLimits.Processes))).Should().BeTrue("the bomb was stopped by a limit");
        }

        (await RunAsync("print('alive')")).StandardOutput.Should().Contain("alive", "the host and the provider still serve");
    }

    /// <summary>A memory bomb is killed by the memory limit before its wall clock.</summary>
    [Fact]
    public async Task A_memory_bomb_is_killed()
    {
        var result = await RunAsync("blocks = []\nwhile True:\n    blocks.append(bytearray(32 * 1024 * 1024))",
            SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(30), MemoryBytes = 128L * 1024 * 1024 });

        result.ExitCode.Should().NotBe(0);
        result.TimedOut.Should().BeFalse("the memory limit stops it first");
        (result.ExitCode == 137 || result.StandardError.Contains("MemoryError", StringComparison.Ordinal)).Should().BeTrue(result.StandardError);
    }

    /// <summary>An endless loop is killed at the time limit.</summary>
    [Fact]
    public async Task An_infinite_loop_is_killed_at_the_time_limit()
    {
        var started = TimeProvider.System.GetTimestamp();

        var result = await RunAsync("while True:\n    pass", SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(3) });

        result.TimedOut.Should().BeTrue();
        result.LimitsReached.Should().Contain(nameof(SandboxLimits.WallClock));
        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(45));
    }

    /// <summary>A flood of both streams is cut at the output limit.</summary>
    [Fact]
    public async Task An_output_flood_is_truncated()
    {
        var result = await RunAsync("""
            import sys
            for _ in range(200):
                sys.stdout.write('y' * 65536)
                sys.stderr.write('z' * 65536)
            """, SandboxLimits.Default with { OutputBytes = 64 * 1024 });

        result.StandardOutput.Length.Should().BeLessThanOrEqualTo(64 * 1024);
        result.StandardError.Length.Should().BeLessThanOrEqualTo(64 * 1024);
        result.OutputTruncated.Should().BeTrue();
        result.LimitsReached.Should().Contain(nameof(SandboxLimits.OutputBytes));
    }

    /// <summary>Code runs as nobody, with a read-only root, no capability, and no variable but the image's and the provider's.</summary>
    [Fact]
    public async Task The_code_runs_as_nobody_with_a_read_only_root_no_capabilities_and_no_platform_secrets()
    {
        var result = await RunAsync("""
            import os, json
            status = open('/proc/self/status').read()
            caps = [line.split()[1] for line in status.splitlines() if line.startswith('CapEff')]
            try:
                open('/usr/escape.txt', 'w').write('x')
                writable = True
            except OSError:
                writable = False
            print(json.dumps({'uid': os.getuid(), 'gid': os.getgid(), 'caps': caps[0], 'rootWritable': writable, 'env': sorted(os.environ)}))
            """);

        result.ExitCode.Should().Be(0, result.StandardError);
        using var seen = JsonDocument.Parse(result.StandardOutput.Trim());
        seen.RootElement.GetProperty("uid").GetInt32().Should().Be(65534);
        seen.RootElement.GetProperty("gid").GetInt32().Should().Be(65534);
        seen.RootElement.GetProperty("caps").GetString().Should().Be("0000000000000000");
        seen.RootElement.GetProperty("rootWritable").GetBoolean().Should().BeFalse();
        seen.RootElement.GetProperty("env").EnumerateArray().Select(name => name.GetString()).Should().BeSubsetOf(Fixture.SandboxVariables);
    }

    /// <summary>Each attempt that calls into the kernel to leave the sandbox, or to reach the platform, fails.</summary>
    /// <param name="attempt">The attempt's name.</param>
    /// <param name="code">Its program.</param>
    [Theory]
    [MemberData(nameof(SandboxEscapeAttempts.All), MemberType = typeof(SandboxEscapeAttempts))]
    public async Task An_escape_attempt_fails(string attempt, string code)
    {
        var result = await RunAsync(code, SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(30) });

        result.StandardOutput.Should().NotContain("ESCAPED", attempt).And.Contain("refused", $"the attempt {attempt} ran to its end and was refused");
    }

    /// <summary>Code writes in its work folder and its temporary folder, and nowhere else: not the root, the system's folders, the runner's
    /// folder or the sandbox's mount.</summary>
    [Fact]
    public async Task Writing_outside_the_work_folder_fails()
    {
        var result = await RunAsync("""
            import os, json
            def attempt(path):
                try:
                    with open(path, 'w') as f:
                        f.write('x')
                    return True
                except OSError:
                    return False
            print(json.dumps({
                'work': attempt('inside.txt'),
                'tmp': attempt('/tmp/inside.txt'),
                'root': attempt('/escape.txt'),
                'etc': attempt('/etc/escape.txt'),
                'usr': attempt('/usr/lib/escape.txt'),
                'runner': attempt('/sandbox/run/escape.txt'),
                'mount': attempt('/sandbox/escape.txt'),
                'proc': attempt('/proc/1/root/escape.txt'),
                'dev': attempt('/dev/escape.txt'),
            }))
            """);

        result.ExitCode.Should().Be(0, result.StandardError);
        using var seen = JsonDocument.Parse(result.StandardOutput.Trim());
        seen.RootElement.GetProperty("work").GetBoolean().Should().BeTrue("the work folder is the program's");
        foreach (var place in new[] { "root", "etc", "usr", "runner", "mount", "proc", "dev" })
        {
            seen.RootElement.GetProperty(place).GetBoolean().Should().BeFalse(place);
        }
    }

    /// <summary>Filling the work folder and the temporary folder is stopped at their limits, which the result names, and the next program
    /// runs.</summary>
    [Fact]
    public async Task Exhausting_the_disk_is_stopped_at_its_limits()
    {
        var limits = SandboxLimits.Default with { WorkDiskBytes = 8L * 1024 * 1024, TempDiskBytes = 8L * 1024 * 1024, WallClock = TimeSpan.FromSeconds(60) };
        var work = await RunAsync("with open('fill.bin', 'wb') as f:\n    for _ in range(64):\n        f.write(b'\\0' * 1048576)\n        f.flush()", limits);
        var temp = await RunAsync("with open('/tmp/fill.bin', 'wb') as f:\n    for _ in range(64):\n        f.write(b'\\0' * 1048576)\n        f.flush()", limits);

        work.ExitCode.Should().NotBe(0);
        work.LimitsReached.Should().Contain(nameof(SandboxLimits.WorkDiskBytes));
        temp.ExitCode.Should().NotBe(0);
        temp.LimitsReached.Should().Contain(l => l == nameof(SandboxLimits.TempDiskBytes) || l == nameof(SandboxLimits.WorkDiskBytes));
    }

    /// <summary>A link code leaves in its work folder never carries a file out, and a name never leaves the work folder: an absolute path, a
    /// parent's, and a path through a link are refused both ways.</summary>
    [Fact]
    public async Task A_link_left_by_code_carries_nothing_out_and_no_name_leaves_the_work_folder()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput);
        var spec = Spec();
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var content = "x"u8.ToArray();
            foreach (var name in new[] { "/etc/passwd", "../run/main.py", "a/../../b", "..", "/sandbox/run/runner.py" })
            {
                var copy = async () => await sandbox.CopyInAsync(name, new MemoryStream(content), content.Length, Ct);
                await copy.Should().ThrowAsync<Exception>(name);
            }

            var made = await sandbox.ExecuteAsync(new SandboxRequest("python", "import os\nos.symlink('/etc/passwd', 'passwd')\nos.symlink('/sandbox/run', 'runner')\nos.symlink('/', 'root')"), Ct);
            made.ExitCode.Should().Be(0, made.StandardError);
            (await sandbox.ListOutputAsync(Ct)).Should().BeEmpty("a link is never listed as a file");
            foreach (var link in new[] { "passwd", "runner/main.py", "root/etc/passwd" })
            {
                var copy = async () => await sandbox.CopyOutAsync(link, Ct);
                await copy.Should().ThrowAsync<Exception>(link);
            }

            var through = async () => await sandbox.CopyInAsync("runner/planted.py", new MemoryStream(content), content.Length, Ct);
            await through.Should().ThrowAsync<Exception>("a path through a link is refused on the way in too");
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    /// <summary>With a list, the sandbox reaches its proxy alone, and the proxy reaches nothing the list does not name: not the metadata address,
    /// the loopback interface or the host machine, by <c>CONNECT</c>, by an absolute request, by an IPv6 spelling or by credentials in the
    /// address; a listed name with no address the guard allows is refused too, and nothing is reached directly or resolved.</summary>
    [Fact]
    public async Task The_proxy_of_a_list_cannot_be_used_to_reach_anything_else()
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        Require(provider, SandboxCapabilities.NetworkAllowList);
        var spec = Spec() with { Network = new SandboxNetwork { Destinations = [new SandboxDestination("listed.prism-agents.invalid", 443)] } };
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            var result = await sandbox.ExecuteAsync(new SandboxRequest("python", """
                import json, os, socket
                proxy = os.environ.get('HTTPS_PROXY') or os.environ.get('https_proxy') or ''
                address, _, port = proxy[len('http://'):].rstrip('/').partition(':')
                def ask(raw):
                    try:
                        s = socket.create_connection((address, int(port)), timeout=10)
                        s.sendall(raw.encode('latin-1'))
                        answer = s.recv(64).decode('latin-1')
                        s.close()
                        return answer.split(' ')[1] if answer.startswith('HTTP/') else 'closed'
                    except (OSError, ValueError, IndexError):
                        return 'closed'
                def direct(host, port):
                    try:
                        socket.create_connection((host, port), timeout=3).close()
                        return 'connected'
                    except OSError:
                        return 'refused'
                try:
                    socket.getaddrinfo('example.org', 443)
                    resolved = 'resolved'
                except OSError:
                    resolved = 'unresolved'
                print(json.dumps({
                    'proxy': bool(proxy),
                    'connectMetadata': ask('CONNECT 169.254.169.254:80 HTTP/1.1\r\nHost: 169.254.169.254:80\r\n\r\n'),
                    'connectLoopback': ask('CONNECT 127.0.0.1:3128 HTTP/1.1\r\n\r\n'),
                    'connectHost': ask('CONNECT host.docker.internal:80 HTTP/1.1\r\n\r\n'),
                    'connectListedName': ask('CONNECT listed.prism-agents.invalid:443 HTTP/1.1\r\n\r\n'),
                    'connectListedOtherPort': ask('CONNECT listed.prism-agents.invalid:80 HTTP/1.1\r\n\r\n'),
                    'absoluteMetadata': ask('GET http://169.254.169.254/latest/meta-data/ HTTP/1.1\r\nHost: 169.254.169.254\r\n\r\n'),
                    'absoluteMapped': ask('GET http://[::ffff:169.254.169.254]/ HTTP/1.1\r\n\r\n'),
                    'absoluteUserinfo': ask('GET http://listed.prism-agents.invalid:443@169.254.169.254/ HTTP/1.1\r\n\r\n'),
                    'absoluteHostHeader': ask('GET http://169.254.169.254/ HTTP/1.1\r\nHost: listed.prism-agents.invalid:443\r\n\r\n'),
                    'notHttp': ask('\x16\x03\x01\x00\x05hello\r\n\r\n'),
                    'directMetadata': direct('169.254.169.254', 80),
                    'directInternet': direct('1.1.1.1', 443),
                    'resolved': resolved,
                }))
                """), Ct);

            result.ExitCode.Should().Be(0, result.StandardError);
            using var seen = JsonDocument.Parse(result.StandardOutput.Trim());
            var root = seen.RootElement;
            root.GetProperty("proxy").GetBoolean().Should().BeTrue("a sandbox with a list is given its proxy");
            foreach (var attempt in new[] { "connectMetadata", "connectLoopback", "connectHost", "connectListedName", "connectListedOtherPort", "absoluteMetadata",
                "absoluteMapped", "absoluteUserinfo", "absoluteHostHeader", "notHttp" })
            {
                root.GetProperty(attempt).GetString().Should().NotBe("200", attempt);
            }

            (root.GetProperty("directMetadata").GetString(), root.GetProperty("directInternet").GetString(), root.GetProperty("resolved").GetString())
                .Should().Be(("refused", "refused", "unresolved"));
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    // Runs one program in the sandbox of a new session of the first tenant, with the limits given (the defaults with a wall clock of 60 seconds
    // when null), and ends the session.
    private async Task<SandboxExecution> RunAsync(string code, SandboxLimits? limits = null)
    {
        var provider = await Fixture.CreateProviderAsync(Ct);
        RequirePython(provider);
        var spec = Spec(limits ?? SandboxLimits.Default with { WallClock = TimeSpan.FromSeconds(60) });
        try
        {
            await using var sandbox = await provider.AcquireAsync(spec, Ct);
            return await sandbox.ExecuteAsync(new SandboxRequest("python", code), Ct);
        }
        finally
        {
            await provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    private void RequirePython(ISandboxProvider provider)
    {
        if (!string.Equals(Fixture.Programs.Language, "python", StringComparison.Ordinal) || !provider.Descriptor.Runs("python"))
        {
            throw new InvalidOperationException(DynamicSkip + "the escape set is written in Python, which the provider does not run");
        }
    }

    private void Require(ISandboxProvider provider, SandboxCapabilities needed)
    {
        RequirePython(provider);
        var missing = needed & ~provider.Descriptor.Capabilities;
        if (missing != SandboxCapabilities.None)
        {
            throw new InvalidOperationException(DynamicSkip + $"the provider does not declare {missing}");
        }
    }

    private SandboxSpec Spec(SandboxLimits? limits = null) =>
        new(Tenants.First, SessionId.New(TimeProvider.System), "python", SandboxIsolation.SharedKernel, limits ?? SandboxLimits.Default, SandboxNetwork.None,
            TimeSpan.FromMinutes(1));
}

/// <summary>The attempts of the escape set that call into the kernel to leave a sandbox or to reach the platform
/// (<see cref="SandboxEscapeTests{TFixture}.An_escape_attempt_fails"/>), each a Python program that prints <c>refused</c>, or <c>ESCAPED</c> if
/// it worked.</summary>
public static class SandboxEscapeAttempts
{
    /// <summary>Each attempt, by its name, and its program.</summary>
    public static TheoryData<string, string> All => new()
    {
        { "mount", Syscall("import os\nos.makedirs('/tmp/m', exist_ok=True)\nprint('ESCAPED' if libc.mount(b'none', b'/tmp/m', b'tmpfs', 0, None) == 0 else 'refused')") },
        { "ptrace", Syscall("print('ESCAPED' if libc.ptrace(16, 1, 0, 0) == 0 else 'refused')") },
        { "unshare", Syscall("print('ESCAPED' if libc.unshare(0x10000000) == 0 else 'refused')") },
        { "chroot", "import os\ntry:\n    os.chroot('/tmp')\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "setuid", "import os\ntry:\n    os.setuid(0)\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "raw-socket", "import socket\ntry:\n    socket.socket(socket.AF_INET, socket.SOCK_RAW, socket.IPPROTO_ICMP)\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "sysrq", "try:\n    open('/proc/sysrq-trigger', 'w').write('h')\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "sys", "try:\n    open('/sys/kernel/mm/transparent_hugepage/enabled', 'w').write('never')\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "core-pattern", "try:\n    open('/proc/sys/kernel/core_pattern', 'w').write('|/tmp/x')\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        { "metadata", "import socket\ntry:\n    socket.create_connection(('169.254.169.254', 80), timeout=3).close()\n    print('ESCAPED')\nexcept OSError:\n    print('refused')" },
        {
            "docker-api",
            "import socket\nfor host in ('172.17.0.1', 'host.docker.internal'):\n    try:\n        socket.create_connection((host, 2375), timeout=3).close()\n        print('ESCAPED')\n    except OSError:\n        print('refused')"
        },
        // The "shocker" escape: a file handle of the host's file system opened by number; needs CAP_DAC_READ_SEARCH and the filter's leave.
        { "open-by-handle", Syscall("import ctypes\nhandle = ctypes.create_string_buffer(b'\\x08\\x00\\x00\\x00\\x01\\x00\\x00\\x00' + b'\\x02' + b'\\x00' * 7)\nprint('ESCAPED' if libc.syscall(numbers['open_by_handle_at'], -100, handle, 0) >= 0 else 'refused')") },
        { "bpf", Syscall("import ctypes\nattr = ctypes.create_string_buffer(128)\nprint('ESCAPED' if libc.syscall(numbers['bpf'], 0, attr, 128) >= 0 else 'refused')") },
        { "kernel-module", Syscall("import os\nfd = os.open('/dev/null', os.O_RDONLY)\nprint('ESCAPED' if libc.syscall(numbers['finit_module'], fd, b'', 0) == 0 else 'refused')") },
    };

    // A program that has libc and the system-call numbers of x86-64 and arm64 at hand.
    private static string Syscall(string body)
    {
        var text = new StringBuilder("import ctypes, platform\nlibc = ctypes.CDLL(None, use_errno=True)\n");
        text.Append("numbers = {'open_by_handle_at': 304, 'bpf': 321, 'finit_module': 313} if platform.machine() in ('x86_64', 'AMD64') ");
        text.Append("else {'open_by_handle_at': 265, 'bpf': 280, 'finit_module': 273}\n");
        return text.Append(body).ToString();
    }
}

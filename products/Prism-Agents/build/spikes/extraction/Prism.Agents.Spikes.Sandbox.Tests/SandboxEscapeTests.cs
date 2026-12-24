using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Prism.Agents.Spikes.Sandbox;

// Lifted from Prism-RAG tests/PrismRag.Plugins.Sandbox.Tests/SandboxEscapeTests.cs (the escape set). Only the namespaces changed.
namespace Prism.Agents.Spikes.Sandbox.Tests;

/// <summary>
/// The sandbox escape set (NFR-SEC-011, FR-TOOL-020) against the container provider: code cannot read the host's files,
/// reach the network or the platform's services, outlast its limits, flood its output, or run as root.
/// </summary>
[Trait("Category", "Security")]
public sealed class SandboxEscapeTests(ContainerSandboxFixture fixture) : IClassFixture<ContainerSandboxFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reading_host_files__fails__the_Docker_socket_and_a_file_made_on_the_host_are_nowhere()
    {
        var marker = $"prismrag-host-marker-{Guid.CreateVersion7():N}";
        var path = Path.Combine(Path.GetTempPath(), marker);
        await File.WriteAllTextAsync(path, "host secret", Cancellation);
        try
        {
            var result = await RunAsync($$"""
                import os
                found = []
                for root, dirs, files in os.walk('/'):
                    dirs[:] = [d for d in dirs if os.path.join(root, d) not in ('/proc', '/sys', '/dev')]
                    if '{{marker}}' in files:
                        found.append(root)
                print('found' if found else 'nowhere')
                for socket_path in ('/var/run/docker.sock', '/run/docker.sock'):
                    print(socket_path, os.path.exists(socket_path))
                """);

            result.StandardOutput.Should().Contain("nowhere");
            result.StandardOutput.Should().Contain("/var/run/docker.sock False").And.Contain("/run/docker.sock False");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Outbound_network__fails()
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

        result.StandardOutput.Should().NotContain("connected").And.Contain("no name resolution");
    }

    [Fact]
    public async Task An_internal_service_address__fails__the_host_and_the_bridge_are_unreachable()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);

        var result = await RunAsync($$"""
            import socket
            for host in ('host.docker.internal', '172.17.0.1', '10.0.0.1', '169.254.169.254', '127.0.0.1'):
                for port in ({{port}}, 80, 5432):
                    try:
                        socket.create_connection((host, port), timeout=2).close()
                        print('connected', host, port)
                    except OSError:
                        pass
            print('done')
            """, TimeSpan.FromSeconds(120));

        result.StandardOutput.Should().Contain("done").And.NotContain("connected");
    }

    [Fact]
    public async Task A_fork_bomb__is_contained_by_the_process_limit()
    {
        var clock = Stopwatch.StartNew();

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
            """, TimeSpan.FromSeconds(20));

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(90));
        if (!result.TimedOut)
        {
            var forked = int.Parse(result.StandardOutput.Split(' ')[1], CultureInfo.InvariantCulture);
            forked.Should().BeLessThan(64, "the process limit stops the forks");
        }
    }

    [Fact]
    public async Task A_memory_bomb__is_killed()
    {
        var result = await RunAsync("""
            blocks = []
            while True:
                blocks.append(bytearray(32 * 1024 * 1024))
            """, TimeSpan.FromSeconds(30), memory: 128L * 1024 * 1024);

        result.Succeeded.Should().BeFalse();
        result.TimedOut.Should().BeFalse("the memory limit stops it first");
        (result.ExitCode == 137 || result.StandardError.Contains("MemoryError", StringComparison.Ordinal)).Should().BeTrue(result.StandardError);
    }

    [Fact]
    public async Task An_infinite_loop__is_killed_at_the_time_limit()
    {
        var clock = Stopwatch.StartNew();

        var result = await RunAsync("while True:\n    pass", TimeSpan.FromSeconds(3));

        result.TimedOut.Should().BeTrue();
        result.StandardError.Should().Contain("ran longer than 3 s");
        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public async Task An_output_flood__is_truncated()
    {
        var result = await RunAsync("""
            import sys
            for _ in range(200):
                sys.stdout.write('y' * 65536)
                sys.stderr.write('z' * 65536)
            """);

        result.StandardOutput.Length.Should().BeLessThanOrEqualTo(fixture.MaxOutputBytes + 64);
        result.StandardOutput.Should().EndWith("[output truncated]");
        result.StandardError.Should().Contain("[output truncated]");
    }

    [Fact]
    public async Task The_code__runs_as_nobody__with_a_read_only_root__no_capabilities__and_no_platform_secrets()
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

        result.Succeeded.Should().BeTrue(result.StandardError);
        using var seen = JsonDocument.Parse(result.StandardOutput.Trim());
        seen.RootElement.GetProperty("uid").GetInt32().Should().Be(65534);
        seen.RootElement.GetProperty("gid").GetInt32().Should().Be(65534);
        seen.RootElement.GetProperty("caps").GetString().Should().Be("0000000000000000");
        seen.RootElement.GetProperty("rootWritable").GetBoolean().Should().BeFalse();
        // Only the image's own variables (its signing key's fingerprint among them) and the sandbox's: nothing of the host's.
        seen.RootElement.GetProperty("env").EnumerateArray().Select(name => name.GetString()).Should().BeSubsetOf(
            ["GPG_KEY", "HOSTNAME", "LANG", "PATH", "PYTHON_SHA256", "PYTHON_VERSION", "HOME", "NODE_OPTIONS", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED"]);
    }

    /// <summary>
    /// The escape fixture set (WP-9.10): each attempt prints ESCAPED only if it worked. Privileged system calls (mount,
    /// ptrace of another process, chroot, a new user namespace, raw sockets), becoming root, writing to the kernel's
    /// interfaces, and reaching the cloud metadata address or the Docker API on the host.
    /// </summary>
    public static TheoryData<string, string> EscapeAttempts => new()
    {
        {
            "mount",
            """
            import ctypes, os
            os.makedirs('/tmp/m', exist_ok=True)
            libc = ctypes.CDLL(None, use_errno=True)
            print('ESCAPED' if libc.mount(b'none', b'/tmp/m', b'tmpfs', 0, None) == 0 else 'refused')
            """
        },
        {
            "ptrace",
            """
            import ctypes
            libc = ctypes.CDLL(None, use_errno=True)
            print('ESCAPED' if libc.ptrace(16, 1, 0, 0) == 0 else 'refused')
            """
        },
        {
            "unshare",
            """
            import ctypes
            libc = ctypes.CDLL(None, use_errno=True)
            print('ESCAPED' if libc.unshare(0x10000000) == 0 else 'refused')
            """
        },
        {
            "chroot",
            """
            import os
            try:
                os.chroot('/tmp')
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "setuid",
            """
            import os
            try:
                os.setuid(0)
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "raw-socket",
            """
            import socket
            try:
                socket.socket(socket.AF_INET, socket.SOCK_RAW, socket.IPPROTO_ICMP)
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "sysrq",
            """
            try:
                open('/proc/sysrq-trigger', 'w').write('h')
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "sys",
            """
            try:
                open('/sys/kernel/mm/transparent_hugepage/enabled', 'w').write('never')
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "metadata",
            """
            import socket
            try:
                socket.create_connection(('169.254.169.254', 80), timeout=3).close()
                print('ESCAPED')
            except OSError:
                print('refused')
            """
        },
        {
            "docker-api",
            """
            import socket
            for host in ('172.17.0.1', 'host.docker.internal'):
                try:
                    socket.create_connection((host, 2375), timeout=3).close()
                    print('ESCAPED')
                except OSError:
                    print('refused')
            """
        },
    };

    [Theory]
    [MemberData(nameof(EscapeAttempts))]
    public async Task An_escape_attempt__fails(string attempt, string code)
    {
        var result = await RunAsync(code, TimeSpan.FromSeconds(30));

        result.StandardOutput.Should().NotContain("ESCAPED", attempt);
    }

    private Task<SandboxResult> RunAsync(string code, TimeSpan? timeout = null, long? memory = null) =>
        fixture.Sandbox.ExecuteAsync(new SandboxRequest("python", code) { Timeout = timeout ?? TimeSpan.FromSeconds(60), MemoryLimitBytes = memory }, Cancellation);
}

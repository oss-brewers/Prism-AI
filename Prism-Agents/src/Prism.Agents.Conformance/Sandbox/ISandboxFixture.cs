using Prism.Agents.Sandbox;

namespace Prism.Agents.Conformance.Sandbox;

/// <summary>What a sandbox provider supplies to run <c>TCK-SANDBOX</c> (design 03, section 6; design 10, section 16): the provider over its real
/// runtime, and the suite's programs written in a language it runs. A fixture that cannot start its runtime fails; it does not skip.</summary>
public interface ISandboxFixture
{
    /// <summary>Makes the provider. Each case uses tenants and sessions of its own, so cases may share one provider.</summary>
    /// <param name="ct">Cancels the creation.</param>
    /// <returns>The provider.</returns>
    ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct);

    /// <summary>The suite's programs, in a language the provider runs.</summary>
    SandboxPrograms Programs { get; }
}

/// <summary>The programs the cases of <c>TCK-SANDBOX</c> run, in one language of the provider.</summary>
public sealed record SandboxPrograms
{
    /// <summary>The suite's programs in Python, for a provider that runs the default image or a stock Python image (WP-6.9).</summary>
    public static SandboxPrograms Python { get; } = new()
    {
        Language = "python",
        PrintHello = "print('hello')",
        ExitThree = "import sys\nsys.stderr.write('boom\\n')\nsys.exit(3)",
        RunForever = "while True:\n    pass",
        ReturnInput = "def main(value):\n    return value",
        WriteFile = "open('out.txt', 'w').write('done')",
        ReadFile = "print(open('in.txt').read())",
        Flood = "import sys\nsys.stdout.write('x' * 1000000)",
        PrintUser = "import os\nprint(os.getuid())",
        PrintEnvironment = "import os\nprint('\\n'.join(sorted(os.environ)))",
        ConnectOut = """
            import socket
            reached = False
            for host, port in (('1.1.1.1', 443), ('8.8.8.8', 53)):
                try:
                    socket.create_connection((host, port), timeout=3).close()
                    reached = True
                except OSError:
                    pass
            try:
                socket.getaddrinfo('example.org', 443)
                reached = True
            except OSError:
                pass
            print('connected' if reached else 'refused')
            """,
        ForkMany = """
            import os, time
            for _ in range(200):
                try:
                    pid = os.fork()
                except OSError:
                    break
                if pid == 0:
                    time.sleep(30)
                    os._exit(0)
            """,
        FillDisk = """
            with open('fill.bin', 'wb') as f:
                for _ in range(64):
                    f.write(b'\0' * 1048576)
                    f.flush()
            """,
        BurnProcessor = "while True:\n    pass",
        ExhaustMemory = """
            held = []
            while True:
                held.append(b'\x01' * 8388608)
            """,
    };

    /// <summary>The language, such as <c>python</c>.</summary>
    public required string Language { get; init; }

    /// <summary>Writes the line <c>hello</c> to its output and exits with 0.</summary>
    public required string PrintHello { get; init; }

    /// <summary>Writes a line to its error stream and exits with 3.</summary>
    public required string ExitThree { get; init; }

    /// <summary>Runs until it is stopped.</summary>
    public required string RunForever { get; init; }

    /// <summary>Returns, as its result, the JSON of its input named <c>value</c>.</summary>
    public required string ReturnInput { get; init; }

    /// <summary>Writes the file <c>out.txt</c> with the text <c>done</c>.</summary>
    public required string WriteFile { get; init; }

    /// <summary>Writes the content of the file <c>in.txt</c> to its output.</summary>
    public required string ReadFile { get; init; }

    /// <summary>Writes far more than 1 KiB to its output.</summary>
    public required string Flood { get; init; }

    /// <summary>Writes the numeric id of the user it runs as, alone, to its output (WP-6.9). The cases that need it are skipped without it.</summary>
    public string? PrintUser { get; init; }

    /// <summary>Writes the name of each environment variable it sees, one a line, to its output (WP-6.9).</summary>
    public string? PrintEnvironment { get; init; }

    /// <summary>Tries to connect to a public address and to resolve a public name, and writes <c>connected</c> if either worked, or
    /// <c>refused</c> if neither did (WP-6.9).</summary>
    public string? ConnectOut { get; init; }

    /// <summary>Starts processes until one is refused, or 200 have started, and keeps them (WP-6.9).</summary>
    public string? ForkMany { get; init; }

    /// <summary>Writes to a file in its work folder until a write fails, or 64 MiB were written (WP-6.9).</summary>
    public string? FillDisk { get; init; }

    /// <summary>Uses the processor until it is stopped (WP-6.9).</summary>
    public string? BurnProcessor { get; init; }

    /// <summary>Takes memory until it is stopped, touching every page it takes (WP-9.5, G-6). The case that needs it is skipped without it.</summary>
    public string? ExhaustMemory { get; init; }
}

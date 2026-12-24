using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Sandbox.Executor.Tests;

// WP-6.6: TCK-EXECUTOR on the executor service (design 10, section 16), over the fake provider in the conformance tier, and over the container
// provider on the machine's container engine in the integration tier.

/// <summary>The executor over the fake provider, with sessions, and the suite's programs in the fake's script.</summary>
public sealed class FakeExecutorFixture : IExecutorFixture, IAsyncLifetime
{
    private ExecutorHost? _host;

    public static SandboxPrograms FakePrograms { get; } = new()
    {
        Language = FakeSandboxProvider.Language,
        PrintHello = "print hello",
        ExitThree = "error failed\nexit 3",
        RunForever = "sleep",
        ReturnInput = "return-input value",
        WriteFile = "write out.txt done",
        ReadFile = "read in.txt",
        Flood = "flood 5000",
    };

    public Uri Address => _host!.Address;

    public string Token => ExecutorHost.TokenA;

    public HttpClient Client => _host!.Client;

    public SandboxPrograms Programs => FakePrograms;

    public async ValueTask InitializeAsync() => _host = await ExecutorHost.StartAsync();

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class ExecutorConformance(FakeExecutorFixture fixture) : ExecutorConformanceTests<FakeExecutorFixture>(fixture), IClassFixture<FakeExecutorFixture>;

/// <summary>The executor over the container provider of this machine, with Python, as it is deployed.</summary>
public sealed class ContainerExecutorFixture : IExecutorFixture, IAsyncLifetime
{
    private Microsoft.AspNetCore.Builder.WebApplication? _app;
    private HttpClient? _client;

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
    };

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public string Token => ExecutorHost.TokenA;

    public HttpClient Client => _client!;

    public SandboxPrograms Programs => Python;

    public async ValueTask InitializeAsync()
    {
        _app = ExecutorApplication.Create(["--environment", "Production", "--urls", "http://127.0.0.1:0",
            "--Prism:Agents:Sandbox:Executor:Callers:0:Name=runtime-a", $"--Prism:Agents:Sandbox:Executor:Callers:0:Token={ExecutorHost.TokenA}"]);
        await _app.StartAsync(TestContext.Current.CancellationToken);
        Address = new Uri(_app.Urls.First().TrimEnd('/') + "/");
        _client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }
}

[Trait("Category", "Integration")]
public sealed class ContainerExecutorConformance(ContainerExecutorFixture fixture) : ExecutorConformanceTests<ContainerExecutorFixture>(fixture), IClassFixture<ContainerExecutorFixture>;

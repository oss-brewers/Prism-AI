using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Sandbox.Remote.Tests;

// WP-6.5: TCK-SANDBOX on the remote provider against the executor service of WP-6.6 (design 10, section 16; release criterion 6), the executor
// running over the fake provider, as a provider's test project derives the suite. The executor over the container provider is WP-6.9's matrix.

/// <summary>The executor over the fake provider, and the remote provider over it, through the outbound guard.</summary>
public sealed class RemoteSandboxFixture : ISandboxFixture, IAsyncLifetime
{
    private ExecutorServer? _executor;
    private RemoteSandboxProvider? _provider;

    public SandboxPrograms Programs { get; } = new()
    {
        Language = FakeSandboxProvider.Language,
        PrintHello = "print hello",
        ExitThree = "error failed\nexit 3",
        RunForever = "sleep",
        ReturnInput = "return-input value",
        WriteFile = "write out.txt done",
        ReadFile = "read in.txt",
        Flood = "flood 5000",
        PrintUser = "whoami",
        PrintEnvironment = "env",
        ConnectOut = "connect",
        ForkMany = "fork 200",
        FillDisk = "fill 67108864",
        BurnProcessor = "burn",
        ExhaustMemory = "alloc 1073741824",
    };

    public async ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct)
    {
        await _provider!.ProbeIsolationAsync(ct);
        return _provider;
    }

    public async ValueTask InitializeAsync()
    {
        _executor = await ExecutorServer.StartAsync();
        _provider = RemoteRig.Provider(_executor.Address);
    }

    public async ValueTask DisposeAsync()
    {
        _provider?.Dispose();
        if (_executor is not null)
        {
            await _executor.DisposeAsync();
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class RemoteSandboxConformance(RemoteSandboxFixture fixture) : SandboxProviderConformanceTests<RemoteSandboxFixture>(fixture), IClassFixture<RemoteSandboxFixture>;

using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>The container provider on the machine's engine, shared by the cases of one class and removed with every container it made when the
/// class ends; the suite's programs in Python. A fixture that cannot reach the engine fails; it does not skip.</summary>
public class ContainerFixture : ISandboxFixture, IAsyncLifetime
{
    /// <summary>The suite's programs, in Python.</summary>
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

    private ContainerSandboxProvider? _provider;

    /// <summary>The provider.</summary>
    public ContainerSandboxProvider Provider => _provider ?? throw new InvalidOperationException("The fixture is not initialised.");

    public SandboxPrograms Programs => Python;

    /// <summary>The settings of the provider; a derived fixture changes them.</summary>
    protected virtual ContainerSandboxOptions Options() => new() { WarmPool = 1 };

    public ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) => ValueTask.FromResult<ISandboxProvider>(Provider);

    /// <summary>A spec for a tenant of the tests, Python, the default limits changed as asked, no network.</summary>
    public static SandboxSpec Spec(TenantId? tenant = null, SandboxLimits? limits = null, string language = "python") =>
        new(tenant ?? TenantId.Parse("container-tests"), SessionId.New(TimeProvider.System), language, SandboxIsolation.SharedKernel, limits ?? SandboxLimits.Default,
            SandboxNetwork.None, TimeSpan.FromMinutes(1));

    /// <summary>Runs one program in the sandbox of a new session, which is then ended, so that the sandbox is removed.</summary>
    public async Task<SandboxExecution> RunAsync(string code, TimeSpan? wallClock = null, long? memory = null, string language = "python", CancellationToken ct = default) =>
        await RunAsync(code, SandboxLimits.Default with { WallClock = wallClock ?? TimeSpan.FromSeconds(60), MemoryBytes = memory ?? SandboxLimits.Default.MemoryBytes }, language, ct);

    /// <summary>Runs one program in the sandbox of a new session with the limits given, then ends the session.</summary>
    public async Task<SandboxExecution> RunAsync(string code, SandboxLimits limits, string language = "python", CancellationToken ct = default)
    {
        var spec = Spec(limits: limits, language: language);
        try
        {
            await using var sandbox = await Provider.AcquireAsync(spec, ct);
            return await sandbox.ExecuteAsync(new SandboxRequest(language, code), ct);
        }
        finally
        {
            await Provider.EndSessionAsync(spec.Tenant, spec.Session, CancellationToken.None);
        }
    }

    /// <summary>The session's sandbox behind a lease the provider returned.</summary>
    internal static ContainerSandbox Of(ISandbox lease) => ((ContainerSandboxLease)lease).Sandbox;

    public virtual ValueTask InitializeAsync()
    {
        _provider = new ContainerSandboxProvider(Options());
        return ValueTask.CompletedTask;
    }

    public virtual async ValueTask DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}

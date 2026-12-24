using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>The container provider on the machine's engine, shared by the cases of one class and removed with every container it made when the
/// class ends; the suite's programs in Python. A fixture that cannot reach the engine fails; it does not skip (design 13, section 6). The cell
/// of WP-6.9's matrix is chosen by the environment: <c>PRISM_AGENTS_SANDBOX_RUNTIME</c> names the runtime (<c>runsc</c> for gVisor; the engine's
/// default when unset) and <c>PRISM_AGENTS_SANDBOX_ENGINE</c> the engine's endpoint (Podman's socket, say; the machine's Docker when unset).</summary>
public class ContainerFixture : ISandboxEscapeFixture, IAsyncLifetime
{
    /// <summary>The variables a sandbox of the provider's default images may hold: the stock Python image's own (its signing key's fingerprint
    /// among them) and the provider's, or, once the release has written the project's image into the defaults (WP-6.7,
    /// <c>sandbox-image-defaults</c>), that image's list (<c>MPLBACKEND</c>, <c>MPLCONFIGDIR</c>, <c>SSL_CERT_FILE</c>), which
    /// <c>SandboxImageTests</c> checks against the image itself.</summary>
    public static IReadOnlyCollection<string> DefaultImageVariables => ImageVariables(ContainerSandboxOptions.DefaultPythonImage);

    /// <summary>The variables of the stock Python image and the provider's.</summary>
    public static IReadOnlyCollection<string> StockImageVariables { get; } =
        ["GPG_KEY", "HOSTNAME", "LANG", "PATH", "PYTHON_SHA256", "PYTHON_VERSION", "HOME", "NODE_OPTIONS", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED"];

    /// <summary>The variables of the project's sandbox image (<c>images/sandbox</c>) and the provider's.</summary>
    public static IReadOnlyCollection<string> ProjectImageVariables { get; } =
        ["HOME", "HOSTNAME", "LANG", "MPLBACKEND", "MPLCONFIGDIR", "NODE_OPTIONS", "PATH", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED", "SSL_CERT_FILE"];

    /// <summary>The variables a sandbox of <paramref name="image"/> may hold: the project's image's list when it is the project's image
    /// (<c>&lt;registry&gt;/prism-agents-sandbox@sha256:…</c>), the stock image's otherwise.</summary>
    public static IReadOnlyCollection<string> ImageVariables(string image) =>
        image.Contains("/prism-agents-sandbox@", StringComparison.Ordinal) ? ProjectImageVariables : StockImageVariables;

    /// <summary>The runtime of this cell of the matrix, from <c>PRISM_AGENTS_SANDBOX_RUNTIME</c>; null for the engine's default.</summary>
    public static string? MatrixRuntime => Environment.GetEnvironmentVariable("PRISM_AGENTS_SANDBOX_RUNTIME") is { Length: > 0 } runtime ? runtime : null;

    /// <summary>The engine of this cell of the matrix, from <c>PRISM_AGENTS_SANDBOX_ENGINE</c>; null for the machine's Docker.</summary>
    public static Uri? MatrixEngine => Environment.GetEnvironmentVariable("PRISM_AGENTS_SANDBOX_ENGINE") is { Length: > 0 } engine ? new Uri(engine) : null;

    public IReadOnlyCollection<string> SandboxVariables => DefaultImageVariables;

    /// <summary>The suite's programs, in Python.</summary>
    public static SandboxPrograms Python => SandboxPrograms.Python;

    private ContainerSandboxProvider? _provider;

    /// <summary>The provider.</summary>
    public ContainerSandboxProvider Provider => _provider ?? throw new InvalidOperationException("The fixture is not initialised.");

    public SandboxPrograms Programs => Python;

    /// <summary>The settings of the provider; a derived fixture changes them.</summary>
    protected virtual ContainerSandboxOptions Options() => new() { WarmPool = 1, Runtime = MatrixRuntime, Endpoint = MatrixEngine };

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

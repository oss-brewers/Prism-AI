using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Sandbox.Executor;

namespace Prism.Agents.Sandbox.Remote.Tests;

// WP-6.9: the matrix's remote cell (design 10, section 16; design 13, section 6; release criterion 6). The executor service runs over the
// container provider of this machine's engine, as it is deployed, and the remote provider over it, through the outbound guard: TCK-SANDBOX and
// the escape set run on that pair. Both need a container engine, so they are in the integration and security tiers, as the container provider's
// own are; a fixture that cannot reach the engine fails, it does not skip (design 13, section 6).

/// <summary>The executor over the container provider (with the runtime of this cell of the matrix, from <c>PRISM_AGENTS_SANDBOX_RUNTIME</c>),
/// the network list allowed, and the remote provider over it with Python and JavaScript.</summary>
public sealed class RemoteContainerFixture : ISandboxEscapeFixture, IAsyncLifetime
{
    private WebApplication? _executor;
    private RemoteSandboxProvider? _provider;

    public SandboxPrograms Programs => SandboxPrograms.Python;

    /// <summary>The variables of the container provider's default images, as its own fixture lists them: the stock image's, or the project's
    /// once the release has written it into the defaults (WP-6.7).</summary>
    public IReadOnlyCollection<string> SandboxVariables { get; } =
        Prism.Agents.Sandbox.Container.ContainerSandboxOptions.DefaultPythonImage.Contains("/prism-agents-sandbox@", StringComparison.Ordinal)
            ? ["HOME", "HOSTNAME", "LANG", "MPLBACKEND", "MPLCONFIGDIR", "NODE_OPTIONS", "PATH", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED", "SSL_CERT_FILE"]
            : ["GPG_KEY", "HOSTNAME", "LANG", "PATH", "PYTHON_SHA256", "PYTHON_VERSION", "HOME", "NODE_OPTIONS", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED"];

    public async ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct)
    {
        await _provider!.ProbeIsolationAsync(ct);
        return _provider;
    }

    public async ValueTask InitializeAsync()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Executor:Callers:0:Name"] = "runtime",
            ["Prism:Agents:Sandbox:Executor:Callers:0:Token"] = RemoteRig.Token,
            ["Prism:Agents:Sandbox:Executor:AllowNetwork"] = "true",
            ["Prism:Agents:Sandbox:Container:WarmPool"] = "0",
            // The escape set gives one case two minutes of wall clock; a deployment's executor may grant more than the default minute.
            ["Prism:Agents:Sandbox:Executor:Limits:WallClock"] = "00:03:00",
        };
        if (Environment.GetEnvironmentVariable("PRISM_AGENTS_SANDBOX_RUNTIME") is { Length: > 0 } runtime)
        {
            settings["Prism:Agents:Sandbox:Container:Runtime"] = runtime;
        }

        _executor = ExecutorApplication.Create(["--environment", "Production", "--urls", "http://127.0.0.1:0"], configure: b =>
        {
            b.Configuration.AddInMemoryCollection(settings);
            b.Logging.ClearProviders();
        });
        await _executor.StartAsync(TestContext.Current.CancellationToken);
        _provider = RemoteRig.Provider(new Uri(_executor.Urls.First().TrimEnd('/') + "/"), o =>
        {
            o.Languages = ["python", "javascript"];
            o.TrustedIsolation = SandboxIsolation.UserSpaceKernel;
        });
    }

    public async ValueTask DisposeAsync()
    {
        _provider?.Dispose();
        if (_executor is not null)
        {
            await _executor.StopAsync(CancellationToken.None);
            await _executor.DisposeAsync();
        }
    }
}

/// <summary><c>TCK-SANDBOX</c> on the remote provider against the executor over the container provider.</summary>
[Trait("Category", "Integration")]
public sealed class RemoteContainerSandboxConformance(RemoteContainerFixture fixture)
    : SandboxProviderConformanceTests<RemoteContainerFixture>(fixture), IClassFixture<RemoteContainerFixture>;

/// <summary>The escape set on the remote provider against the executor over the container provider; in the integration tier too, as it needs
/// the engine.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class RemoteContainerSandboxEscapeTests(RemoteContainerFixture fixture)
    : SandboxEscapeTests<RemoteContainerFixture>(fixture), IClassFixture<RemoteContainerFixture>;

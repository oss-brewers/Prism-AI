using System.Diagnostics;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Conformance;
using PrismRag.Plugins.Sandbox.Remote;

namespace PrismRag.Plugins.Sandbox.Tests;

/// <summary>
/// The remote sandbox against the sandbox executor of the Compose profile <c>sandbox</c> (WP-8.11), in its own image, on a
/// Docker network with no route out as the profile has it. The tests reach it through a proxy on that network and on an
/// ordinary one, as the hosts do through the sandbox network. The image is built when this machine does not have it.
/// </summary>
public sealed class ExecutorSandboxFixture : CodeSandboxFixture
{
    /// <summary>The executor's output limit for the kit's flood case.</summary>
    public const int OutputBytes = 64 * 1024;

    private const string Version = "0.1.0";

    private INetwork? _closed;
    private INetwork? _open;
    private IContainer? _executor;
    private IContainer? _proxy;
    private ServiceProvider? _services;
    private RemoteSandbox? _sandbox;

    public override ICodeSandbox Sandbox => _sandbox ?? throw new InvalidOperationException("The fixture has not started.");

    // The executor's own programs: the inputs are in ../in and the temporary folder is the run's own, as in a container sandbox's /work.
    public override SandboxPrograms Programs { get; } = new("python")
    {
        Print = PythonPrograms.All.Print,
        Sum = PythonPrograms.All.Sum,
        Fail = PythonPrograms.All.Fail,
        Forever = PythonPrograms.All.Forever,
        Flood = PythonPrograms.All.Flood,
        Copy = "text = open('../in/data.txt').read()\nopen('copy.txt', 'w').write(text.upper())",
        WriteMarker = "import os, tempfile\nopen(os.path.join(tempfile.gettempdir(), 'prismrag-marker'), 'w').write('1')\nopen('marker.txt', 'w').write('1')",
        ReadMarker = "import os, tempfile\nprint('present' if os.path.exists(os.path.join(tempfile.gettempdir(), 'prismrag-marker')) or os.path.exists('marker.txt') else 'absent')",
        Connect = PythonPrograms.All.Connect,
        Allocate = PythonPrograms.All.Allocate,
    };

    public override int MaxOutputBytes => OutputBytes + 64;

    public override async ValueTask InitializeAsync()
    {
        await EnsureImageAsync();
        _closed = new NetworkBuilder().WithName($"prismrag-sandbox-{PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid():N}").WithCreateParameterModifier(parameters => parameters.Internal = true).Build();
        _open = new NetworkBuilder().WithName($"prismrag-sandbox-front-{PrismRag.SharedKernel.Ids.IdFactory.System.NewGuid():N}").Build();
        await _closed.CreateAsync();
        await _open.CreateAsync();
        _executor = new ContainerBuilder($"prismrag/sandbox-executor:{Version}")
            .WithNetwork(_closed)
            .WithNetworkAliases("executor")
            .WithEnvironment("Sandbox__MaxOutputBytes", OutputBytes.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .WithTmpfsMount("/work")
            .Build();
        await _executor.StartAsync();
        _proxy = new ContainerBuilder("caddy:2.11-alpine")
            .WithNetwork(_closed)
            .WithNetwork(_open)
            .WithCommand("caddy", "reverse-proxy", "--from", ":8080", "--to", "executor:8080")
            .WithPortBinding(8080, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8080).ForPath("/health")))
            .Build();
        await _proxy.StartAsync();
        var services = new ServiceCollection();
        services.AddHttpClient(RemoteSandbox.ClientName);
        _services = services.BuildServiceProvider();
        var options = new RemoteSandboxOptions { Url = new Uri($"http://{_proxy.Hostname}:{_proxy.GetMappedPublicPort(8080)}/") };
        options.Languages.Remove("javascript");
        _sandbox = new RemoteSandbox(_services.GetRequiredService<IHttpClientFactory>(), options);
        await base.InitializeAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_proxy is not null)
        {
            await _proxy.DisposeAsync();
        }

        if (_executor is not null)
        {
            await _executor.DisposeAsync();
        }

        if (_open is not null)
        {
            await _open.DisposeAsync();
        }

        if (_closed is not null)
        {
            await _closed.DisposeAsync();
        }

        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    private static async Task EnsureImageAsync()
    {
        using var inspect = Process.Start(new ProcessStartInfo("docker", ["image", "inspect", $"prismrag/sandbox-executor:{Version}"]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        await inspect.WaitForExitAsync();
        if (inspect.ExitCode == 0)
        {
            return;
        }

        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "build.ps1")))
        {
            root = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("The solution root was not found.");
        }

        using var build = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-File", "build.ps1", "images", "-Project", "sandbox-executor"]) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true })!;

        // Both streams: Docker says why a build failed on the second (D-R1-97).
        var error = build.StandardError.ReadToEndAsync();
        var output = await build.StandardOutput.ReadToEndAsync() + await error;
        await build.WaitForExitAsync();
        if (build.ExitCode != 0)
        {
            throw new InvalidOperationException($"The image prismrag/sandbox-executor could not be built: {output}");
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class ExecutorSandboxConformance(ExecutorSandboxFixture fixture) : CodeSandboxConformanceTests<ExecutorSandboxFixture>(fixture), IClassFixture<ExecutorSandboxFixture>;

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Spikes.Sandbox;

// Lifted from Prism-RAG tests/PrismRag.Plugins.Sandbox.Tests/SandboxConformance.cs. Only the namespaces changed.
namespace Prism.Agents.Spikes.Sandbox.Tests;

/// <summary>The kit's programs in Python, for the container sandbox: inputs under <c>/work/in</c>, output files in the working folder.</summary>
public static class PythonPrograms
{
    public static SandboxPrograms All { get; } = new("python")
    {
        Print = "print('hello sandbox')",
        Sum = "def main(a, b):\n    return {'sum': a + b}",
        Fail = "import sys\nsys.stderr.write('boom\\n')\nsys.exit(3)",
        Forever = "while True:\n    pass",
        Flood = "import sys\nchunk = 'x' * 65536\nfor _ in range(160):\n    sys.stdout.write(chunk)",
        Copy = "text = open('/work/in/data.txt').read()\nopen('copy.txt', 'w').write(text.upper())",
        WriteMarker = "open('/tmp/prismrag-marker', 'w').write('1')\nopen('marker.txt', 'w').write('1')",
        ReadMarker = "import os\nprint('present' if os.path.exists('/tmp/prismrag-marker') or os.path.exists('/work/out/marker.txt') else 'absent')",
        Connect = "import socket\ndef main(host, port):\n    try:\n        socket.create_connection((host, port), timeout=3).close()\n        print('connected')\n    except OSError as error:\n        print('refused', error)",
        Allocate = "blocks = []\nfor _ in range(64):\n    blocks.append(bytearray(16 * 1024 * 1024))\nprint(len(blocks))",
    };
}

/// <summary>The container sandbox on the machine's Docker, with a small output limit and one warm container.</summary>
public sealed class ContainerSandboxFixture : CodeSandboxFixture
{
    public const int OutputKb = 64;

    private readonly ContainerSandbox _sandbox = new(new ContainerSandboxOptions { MaxOutputKb = OutputKb, WarmPool = 1 }, TimeProvider.System);

    public override ICodeSandbox Sandbox => _sandbox;

    public ContainerSandbox Container => _sandbox;

    public override SandboxPrograms Programs => PythonPrograms.All;

    public override int MaxOutputBytes => OutputKb * 1024;

    public override async ValueTask DisposeAsync()
    {
        await _sandbox.DisposeAsync();
        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class ContainerSandboxConformance(ContainerSandboxFixture fixture) : CodeSandboxConformanceTests<ContainerSandboxFixture>(fixture), IClassFixture<ContainerSandboxFixture>
{
    [Fact]
    public async Task JavaScript__runs_with_its_inputs_and_returns_its_value()
    {
        var result = await Fixture.Sandbox.ExecuteAsync(
            new SandboxRequest("javascript", "function main({ a, b }) { console.log('js'); return { sum: a + b }; }") { Inputs = new Dictionary<string, string> { ["a"] = "4", ["b"] = "5" } },
            Cancellation);

        result.Succeeded.Should().BeTrue(result.StandardError);
        result.StandardOutput.Should().Contain("js");
        JsonDocument.Parse(result.Result!).RootElement.GetProperty("sum").GetInt32().Should().Be(9);
    }

    [Fact]
    public async Task An_error_in_the_code__is_its_traceback_and_a_failed_exit()
    {
        var result = await Fixture.Sandbox.ExecuteAsync(new SandboxRequest("python", "raise ValueError('wrong value')"), Cancellation);

        result.Succeeded.Should().BeFalse();
        result.ExitCode.Should().Be(1);
        result.StandardError.Should().Contain("ValueError: wrong value");
    }
}

/// <summary>
/// An executor of the remote sandbox protocol in the test process. Its language, <c>script</c>, has one command per
/// program; it keeps nothing between runs and lets nothing out.
/// </summary>
public sealed class FakeExecutor : IAsyncDisposable
{
    public const string Token = "executor-token";

    public const int OutputLimit = 64 * 1024;

    private readonly WebApplication _app;

    private FakeExecutor(WebApplication app) => _app = app;

    public Uri Address { get; private set; } = null!;

    /// <summary>The status <c>/execute</c> answers instead of running, when set.</summary>
    public int? Refuse { get; set; }

    public int Requests { get; private set; }

    public static async Task<FakeExecutor> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var executor = new FakeExecutor(app);
        app.MapGet("/health", (HttpContext context) => Authorized(context) ? Results.Ok(new { languages = new[] { "script" } }) : Results.Unauthorized());
        app.MapPost("/execute", async (HttpContext context) =>
        {
            executor.Requests++;
            if (!Authorized(context))
            {
                return Results.Unauthorized();
            }

            if (executor.Refuse is { } status)
            {
                return Results.Text("refused on purpose", statusCode: status);
            }

            var request = await context.Request.ReadFromJsonAsync<RemoteExecuteRequest>(context.RequestAborted);
            return request!.Language != "script"
                ? Results.BadRequest(new { error = $"The executor does not run {request.Language}." })
                : Results.Json(await RunAsync(request, context.RequestAborted));
        });
        await app.StartAsync(cancellationToken);
        executor.Address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/");
        return executor;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static bool Authorized(HttpContext context) => context.Request.Headers.Authorization.ToString() == "Bearer " + Token;

    private static async Task<RemoteExecuteResponse> RunAsync(RemoteExecuteRequest request, CancellationToken cancellationToken)
    {
        RemoteExecuteResponse Done(string stdout, string stderr = "", int exit = 0, JsonNode? result = null, IReadOnlyList<RemoteSandboxFile>? files = null, bool timedOut = false) =>
            new(exit, stdout, stderr, result, files ?? [], 5, timedOut);

        switch (request.Code.Split(' ')[0])
        {
            case "print":
                return Done(request.Code["print ".Length..] + "\n");
            case "sum":
                return Done(string.Empty, result: new JsonObject { ["sum"] = request.Inputs["a"]!.GetValue<double>() + request.Inputs["b"]!.GetValue<double>() });
            case "fail":
                return Done(string.Empty, "boom\n", 3);
            case "forever":
                await Task.Delay(TimeSpan.FromMilliseconds(request.TimeoutMs), cancellationToken);
                return Done(string.Empty, "[stopped]", 137, timedOut: true);
            case "flood":
                return Done(new string('x', OutputLimit) + "\n[output truncated]");
            case "copy":
                var data = Encoding.UTF8.GetString(Convert.FromBase64String(request.Files.Single(file => file.Name == "data.txt").Content));
                return Done(string.Empty, files: [new RemoteSandboxFile("copy.txt", Convert.ToBase64String(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))]);
            case "write-marker":
                return Done(string.Empty);
            case "read-marker":
                return Done("absent\n");
            case "connect":
                return Done("refused\n");
            case "inputs":
                return Done(JsonSerializer.Serialize(request.Inputs) + "|" + request.TimeoutMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
            case "allocate":
                return request.MemoryBytes is < 1024L * 1024 * 1024 ? Done(string.Empty, "out of memory", 137) : Done("64\n");
            default:
                return Done(string.Empty, $"unknown command {request.Code}", 2);
        }
    }
}

/// <summary>The remote sandbox against the fake executor.</summary>
public sealed class RemoteSandboxFixture : CodeSandboxFixture
{
    private ServiceProvider? _services;

    public FakeExecutor Executor { get; private set; } = null!;

    public RemoteSandbox Remote { get; private set; } = null!;

    public override ICodeSandbox Sandbox => Remote;

    public override SandboxPrograms Programs { get; } = new("script")
    {
        Print = "print hello sandbox",
        Sum = "sum",
        Fail = "fail",
        Forever = "forever",
        Flood = "flood",
        Copy = "copy",
        WriteMarker = "write-marker",
        ReadMarker = "read-marker",
        Connect = "connect",
        Allocate = "allocate",
    };

    public override int MaxOutputBytes => FakeExecutor.OutputLimit + 64;

    public IHttpClientFactory Clients => _services!.GetRequiredService<IHttpClientFactory>();

    public override async ValueTask InitializeAsync()
    {
        Executor = await FakeExecutor.StartAsync(TestContext.Current.CancellationToken);
        var services = new ServiceCollection();
        services.AddHttpClient(RemoteSandbox.ClientName);
        _services = services.BuildServiceProvider();
        Remote = Create(Executor.Address, FakeExecutor.Token);
        await base.InitializeAsync();
    }

    public RemoteSandbox Create(Uri? url, string? token)
    {
        var options = new RemoteSandboxOptions { Url = url, Token = token };
        options.Languages.Clear();
        options.Languages.Add("script");
        return new RemoteSandbox(Clients, options);
    }

    public override async ValueTask DisposeAsync()
    {
        await Executor.DisposeAsync();
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        await base.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class RemoteSandboxConformance(RemoteSandboxFixture fixture) : CodeSandboxConformanceTests<RemoteSandboxFixture>(fixture), IClassFixture<RemoteSandboxFixture>;

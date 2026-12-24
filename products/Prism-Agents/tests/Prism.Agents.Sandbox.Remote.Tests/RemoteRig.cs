using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Sandbox.Executor;
using Prism.Agents.Security;
using Prism.Agents.Testing.Sandbox;
using Prism.Gateway.Hosting;

namespace Prism.Agents.Sandbox.Remote.Tests;

/// <summary>What the remote provider's tests share: the outbound guard of the core, a secret provider with the executor's token, the executor
/// service over the fake provider, stub executors, and the provider over any of them.</summary>
internal static class RemoteRig
{
    public const string Token = "token-of-the-runtime-0123456789abcdefghijk";
    public const string TokenSecret = "sandbox-executor-token";

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The guard's clients, allowed to reach the loopback interface over plain HTTP, as a test needs; or with the guard's defaults.</summary>
    public static IGuardedHttpClientFactory Guard(bool loopback = true)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o =>
        {
            if (loopback)
            {
                o.Http.Outbound.RequireTls = false;
                o.Http.Outbound.AllowPrivateNetworks = true;
            }
        });
        return services.BuildServiceProvider().GetRequiredService<IGuardedHttpClientFactory>();
    }

    /// <summary>A secret provider that holds the executor's token, and counts what it was asked.</summary>
    public static ISecretProvider Secrets(string token = Token)
    {
        var secrets = Substitute.For<ISecretProvider>();
        secrets.GetAsync(Arg.Is<SecretReference>(r => r.Name == TokenSecret), null, Arg.Any<CancellationToken>()).Returns(ValueTask.FromResult(new SecretValue(token)));
        return secrets;
    }

    public static RemoteSandboxProvider Provider(Uri url, Action<RemoteSandboxOptions>? configure = null, IGuardedHttpClientFactory? guard = null, string token = Token, TimeProvider? time = null)
    {
        // The executors of the tests listen on the loopback interface over plain http, which the provider's own setting allows (R-16).
        var options = new RemoteSandboxOptions
        {
            Url = url,
            TokenSecret = TokenSecret,
            TrustedIsolation = SandboxIsolation.UserSpaceKernel,
            Languages = [FakeSandboxProvider.Language],
            AllowPlainHttp = url.Scheme == Uri.UriSchemeHttp,
        };
        configure?.Invoke(options);
        return new RemoteSandboxProvider(options, guard ?? Guard(), Secrets(token), time);
    }

    public static SandboxSpec Spec(SandboxLimits? limits = null, SessionId? session = null, Tenancy.TenantId? tenant = null, SandboxIsolation minimum = SandboxIsolation.SharedKernel,
        SandboxNetwork? network = null) =>
        new(tenant ?? new Tenancy.TenantId("acme"), session ?? SessionId.New(TimeProvider.System), FakeSandboxProvider.Language, minimum, limits ?? SandboxLimits.Default,
            network ?? SandboxNetwork.None, TimeSpan.FromMinutes(5));
}

/// <summary>The executor service on Kestrel on the loopback interface, over the fake provider, with one caller.</summary>
internal sealed class ExecutorServer : IAsyncDisposable
{
    private ExecutorServer(WebApplication app, FakeSandboxProvider fake)
    {
        App = app;
        Fake = fake;
        Address = new Uri(app.Urls.First().TrimEnd('/') + "/");
    }

    public WebApplication App { get; }

    public FakeSandboxProvider Fake { get; }

    public Uri Address { get; }

    public static async Task<ExecutorServer> StartAsync(FakeSandboxProvider? fake = null, Action<Dictionary<string, string?>>? settings = null)
    {
        fake ??= new FakeSandboxProvider();
        var configuration = new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Executor:Callers:0:Name"] = "runtime",
            ["Prism:Agents:Sandbox:Executor:Callers:0:Token"] = RemoteRig.Token,
            ["Prism:Agents:Sandbox:Executor:ReapInterval"] = "1.00:00:00",
        };
        settings?.Invoke(configuration);
        var app = ExecutorApplication.Create(["--environment", "Production", "--urls", "http://127.0.0.1:0"], fake, b =>
        {
            b.Configuration.AddInMemoryCollection(configuration);
            b.Logging.ClearProviders();
        });
        await app.StartAsync(RemoteRig.Ct);
        return new ExecutorServer(app, fake);
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
    }
}

/// <summary>An executor of the test's own: each route answered by a handler, every request recorded with its method, path and headers.</summary>
internal sealed class StubExecutor : IAsyncDisposable
{
    private readonly ConcurrentQueue<(string Method, string Path, string? Authorization, string? Version, string Body)> _requests = new();

    private StubExecutor(WebApplication app) => App = app;

    public WebApplication App { get; private set; }

    public Uri Address => new(App.Urls.First().TrimEnd('/') + "/");

    public IReadOnlyList<(string Method, string Path, string? Authorization, string? Version, string Body)> Requests => [.. _requests];

    public static async Task<StubExecutor> StartAsync(Func<HttpContext, string, Task> handle)
    {
        var builder = WebApplication.CreateBuilder(["--urls", "http://127.0.0.1:0"]);
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var stub = new StubExecutor(app);
        app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            stub._requests.Enqueue((context.Request.Method, context.Request.Path.Value ?? string.Empty, context.Request.Headers.Authorization.ToString(),
                context.Request.Headers["Prism-Sandbox-Protocol"].ToString(), body));
            await handle(context, body);
        });
        await app.StartAsync(RemoteRig.Ct);
        return stub;
    }

    /// <summary>A stub of protocol 1.0, as Prism-RAG's executor of today: no capabilities route, no isolation level, two limits.</summary>
    public static Task<StubExecutor> Protocol10Async() => StartAsync(async (context, body) =>
    {
        switch (context.Request.Path.Value)
        {
            case "/health":
                await context.Response.WriteAsJsonAsync(new { languages = new[] { FakeSandboxProvider.Language } });
                break;
            case "/execute":
                await context.Response.WriteAsJsonAsync(new { exitCode = 0, stdout = "hello from 1.0\n", stderr = "", result = (object?)null, files = Array.Empty<object>(), durationMs = 5, timedOut = false });
                break;
            default:
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                break;
        }
    });

    /// <summary>A stub whose capabilities are the given JSON, and whose other routes answer as a 1.1 executor with one sandbox.</summary>
    public static Task<StubExecutor> WithCapabilitiesAsync(string capabilities, Func<HttpContext, string, Task>? execute = null) => StartAsync(async (context, body) =>
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (path == "/capabilities")
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(capabilities);
        }
        else if (path == "/health")
        {
            await context.Response.WriteAsJsonAsync(new { languages = new[] { FakeSandboxProvider.Language } });
        }
        else if (path.StartsWith("/sessions/", StringComparison.Ordinal) && context.Request.Method == "POST")
        {
            await context.Response.WriteAsJsonAsync(new { isNew = true, isolation = "user-space-kernel", imageDigest = "sha256:" + new string('1', 64) });
        }
        else if (path == "/execute" && execute is not null)
        {
            await execute(context, body);
        }
        else if (path == "/execute")
        {
            await context.Response.WriteAsJsonAsync(new { exitCode = 0, stdout = "ran\n", stderr = "", result = (object?)null, durationMs = 1, timedOut = false, isolation = "user-space-kernel" });
        }
        else if (context.Request.Method == "DELETE")
        {
            await context.Response.WriteAsJsonAsync(new { ended = true });
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
    });

    /// <summary>Capabilities of 1.1 at a version, with sessions and file streams, the fake's language, and the design's limits.</summary>
    public static string Capabilities(string version = "1.1", string? versions = null, string isolation = "user-space-kernel", bool sessions = true, bool allowList = false, int processes = 64) => $$"""
        {"protocolVersion":"{{version}}",{{(versions is null ? string.Empty : $"\"protocolVersions\":{versions},")}}"isolation":"{{isolation}}","languages":["{{FakeSandboxProvider.Language}}"],
         "sessions":{{(sessions ? "true" : "false")}},"fileStreams":{{(sessions ? "true" : "false")}},"network":{"allowList":{{(allowList ? "true" : "false")}}},
         "limits":{"timeoutMs":60000,"memoryBytes":536870912,"cpuCount":1,"cpuTimeMs":60000,"processes":{{processes}},"diskBytes":268435456,"tempDiskBytes":67108864,
                   "outputBytes":1048576,"fileBytes":16777216,"executionFileBytes":67108864,"executionFiles":64},"maxIdleSeconds":3600}
        """;

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
    }
}

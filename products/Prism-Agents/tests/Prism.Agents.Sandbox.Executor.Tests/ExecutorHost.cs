using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;

namespace Prism.Agents.Sandbox.Executor.Tests;

/// <summary>The executor service on Kestrel on the loopback interface, over a sandbox provider of the test's, with two callers.</summary>
internal sealed class ExecutorHost : IAsyncDisposable
{
    public const string TokenA = "token-of-runtime-a-0123456789abcdefghij";
    public const string TokenB = "token-of-runtime-b-0123456789abcdefghij";

    private ExecutorHost(WebApplication app, Uri address, CountingProvider provider)
    {
        App = app;
        Address = address;
        Provider = provider;
        Client = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromMinutes(2) };
    }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public WebApplication App { get; }

    public Uri Address { get; }

    public CountingProvider Provider { get; }

    public HttpClient Client { get; }

    public ExecutorService Service => App.Services.GetRequiredService<ExecutorService>();

    /// <summary>The fake provider with sessions, whose language is <c>fake-script</c>.</summary>
    public static FakeSandboxProvider Fake() => new();

    public static async Task<ExecutorHost> StartAsync(ISandboxProvider? provider = null, Action<Dictionary<string, string?>>? settings = null, TimeProvider? time = null,
        string environment = "Production")
    {
        var counting = new CountingProvider(provider ?? Fake());
        var configuration = new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Executor:Callers:0:Name"] = "runtime-a",
            ["Prism:Agents:Sandbox:Executor:Callers:0:Token"] = TokenA,
            ["Prism:Agents:Sandbox:Executor:Callers:1:Name"] = "runtime-b",
            ["Prism:Agents:Sandbox:Executor:Callers:1:Token"] = TokenB,
            ["Prism:Agents:Sandbox:Executor:ReapInterval"] = "1.00:00:00",
        };
        settings?.Invoke(configuration);
        var app = ExecutorApplication.Create(["--environment", environment, "--urls", "http://127.0.0.1:0"], counting, b =>
        {
            b.Configuration.AddInMemoryCollection(configuration);
            b.Logging.ClearProviders();
            if (time is not null)
            {
                b.Services.AddSingleton(time);
            }
        });
        try
        {
            await app.StartAsync(Ct);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return new ExecutorHost(app, new Uri(app.Urls.First().TrimEnd('/') + "/"), counting);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync(CancellationToken.None);
        await App.DisposeAsync();
    }
}

/// <summary>A provider that counts what is asked of it.</summary>
internal sealed class CountingProvider(ISandboxProvider inner) : ISandboxProvider
{
    private readonly ConcurrentQueue<SandboxSpec> _acquired = new();
    private readonly ConcurrentQueue<(TenantId Tenant, SessionId Session)> _ended = new();

    public ISandboxProvider Inner => inner;

    public IReadOnlyList<SandboxSpec> Acquired => [.. _acquired];

    public IReadOnlyList<(TenantId Tenant, SessionId Session)> Ended => [.. _ended];

    public SandboxProviderDescriptor Descriptor => inner.Descriptor;

    public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => inner.ProbeIsolationAsync(ct);

    /// <summary>When set, every acquisition is refused with it, as a provider that holds its most sandboxes refuses.</summary>
    public Exception? AcquireFailure { get; set; }

    public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        _acquired.Enqueue(spec);
        return AcquireFailure is { } failure ? ValueTask.FromException<ISandbox>(failure) : inner.AcquireAsync(spec, ct);
    }

    public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);

    public ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        _ended.Enqueue((tenant, session));
        return inner.EndSessionAsync(tenant, session, ct);
    }
}

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Prism.Agents.SampleTests;

/// <summary>WP-8.9, adding to WP-1.3's (DX-1): the quick start, run in this process, starts no service of its own and opens no port. Its host
/// is caught as the generic host announces it, and its registrations read before it starts: no server, and no background service but the
/// runtime's and Prism Gateway's own.</summary>
[Trait("Category", "Samples")]
public sealed class EmbeddedRuntimeTests
{
    [Fact]
    public async Task The_quick_start_starts_no_service_and_opens_no_port()
    {
        var built = new ConcurrentQueue<(bool Server, List<string> Hosted)>();
        using var subscription = DiagnosticListener.AllListeners.Subscribe(new HostObserver(built));
        var entry = Assembly.Load("QuickStart").EntryPoint!;
        string[] arguments = ["--environment", "Development", "--Prism:Gateway:Secrets:anthropic="];

        await Task.Run(() => entry.Invoke(null, [arguments]), TestContext.Current.CancellationToken);

        var (server, hosted) = built.Should().ContainSingle("the quick start builds one host").Subject;
        server.Should().BeFalse("no server is registered, so no port is opened");
        hosted.Should().NotBeEmpty().And.OnlyContain(t => t.StartsWith("Prism.Agents.", StringComparison.Ordinal) || t.StartsWith("Prism.Gateway.", StringComparison.Ordinal)
            || t.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal), $"the background services are the runtime's and the gateway's: {string.Join(", ", hosted)}");
        hosted.Should().NotContain(t => t.Contains("AspNetCore", StringComparison.Ordinal) || t.Contains("Kestrel", StringComparison.Ordinal) || t.Contains("Workflow", StringComparison.Ordinal),
            "no web server and no durable host: the in-process host runs runs in the program's own process");
    }

    // Records each host the generic host announces as built: whether it registers a server, and the types of its background services.
    private sealed class HostObserver(ConcurrentQueue<(bool Server, List<string> Hosted)> built) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>
    {
        private readonly List<IDisposable> _subscriptions = [];

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "Microsoft.Extensions.Hosting")
            {
                lock (_subscriptions)
                {
                    _subscriptions.Add(value.Subscribe(this));
                }
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value is { Key: "HostBuilt", Value: IHost host } && host.Services.GetService<IServiceProviderIsService>() is { } registered
                && registered.IsService(typeof(IAgentRunner)))
            {
                // ASP.NET Core's server interface, when its assembly is loaded at all: the quick start does not reference it.
                var serverType = Type.GetType("Microsoft.AspNetCore.Hosting.Server.IServer, Microsoft.AspNetCore.Hosting.Server.Abstractions", throwOnError: false);
                var server = serverType is not null && registered.IsService(serverType);
                built.Enqueue((server, [.. host.Services.GetServices<IHostedService>().Select(s => s.GetType().FullName ?? s.GetType().Name)]));
            }
        }

        public void OnCompleted()
        {
        }

        public void OnError(Exception error)
        {
        }
    }
}

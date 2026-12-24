using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>Ties the in-process host to the application's lifetime (design 08, section 2): on <c>ApplicationStopping</c> the host starts no
/// new step, and when the host's services stop it lets the steps in flight commit until the shutdown's deadline and ends the runs that cannot
/// continue with <c>host.lost</c>. Does nothing when the host registered another run host.</summary>
internal sealed class InProcessRunHostLifetime(IServiceProvider services) : IHostedService
{
    private CancellationTokenRegistration _stopping;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IRunHost>() is InProcessRunHost host && services.GetService<IHostApplicationLifetime>() is { } lifetime)
        {
            _stopping = lifetime.ApplicationStopping.Register(host.RequestStop);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.DisposeAsync();
        if (services.GetService<IRunHost>() is InProcessRunHost host)
        {
            await host.ShutdownAsync(cancellationToken);
        }
    }
}

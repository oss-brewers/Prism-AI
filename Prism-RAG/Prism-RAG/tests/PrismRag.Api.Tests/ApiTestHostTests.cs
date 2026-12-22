using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Api.Tests;

/// <summary>
/// What the tests' own host leaves behind (D-R1-83). A mutation run breaks the start of the host again and again in one
/// process; hosts that were not disposed of kept their watchers of files until Linux allowed no more and no host started.
/// </summary>
[Trait("Category", "Component")]
public sealed class ApiTestHostTests(PostgresFixture server) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_host_that_fails_to_start__is_disposed_of()
    {
        var failing = new FailingService();

        var start = () => ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Configure = builder => builder.Services.AddSingleton<IHostedService>(_ => failing),
            },
            TestContext.Current.CancellationToken);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage(FailingService.Message);
        failing.Disposed.Should().BeTrue("the caller was given no host to dispose of");
    }

    private sealed class FailingService : IHostedService, IDisposable
    {
        public const string Message = "This host does not start.";

        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => throw new InvalidOperationException(Message);

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose() => Disposed = true;
    }
}

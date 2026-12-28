using System.Net;
using System.Net.Sockets;

namespace Prism.Studio.E2E.Tests;

/// <summary>The harness's wait for a host: a request that times out on the client is "not ready yet", not a failure of the test (found at T12.1).</summary>
public sealed class HostProcessTests
{
    [Fact]
    public async Task A_host_that_accepts_but_never_answers_is_waited_for_until_the_deadline()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = new List<TcpClient>();
        using var stop = new CancellationTokenSource();
        var accepting = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                accepted.Add(await listener.AcceptTcpClientAsync(stop.Token));
            }
        }, TestContext.Current.CancellationToken);
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");

        var status = await HostProcess.PollAsync(address, "/health/ready", TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(300), () => false, TestContext.Current.CancellationToken);

        status.Should().BeNull("no request was answered before the deadline");
        await stop.CancelAsync();
        await FluentActions.Awaiting(() => accepting).Should().ThrowAsync<OperationCanceledException>();
        accepted.ForEach(c => c.Dispose());
    }

    [Fact]
    public async Task The_callers_own_cancellation_still_ends_the_wait()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await FluentActions.Awaiting(() => HostProcess.PollAsync(new Uri("http://127.0.0.1:9"), "/", TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), () => false, cancelled.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_process_that_has_exited_ends_the_wait_at_once() =>
        (await HostProcess.PollAsync(new Uri("http://127.0.0.1:9"), "/", TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), () => true, TestContext.Current.CancellationToken)).Should().BeNull();
}

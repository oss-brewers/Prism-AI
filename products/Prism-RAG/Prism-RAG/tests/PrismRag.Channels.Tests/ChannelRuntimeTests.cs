using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Channels.Application;
using PrismRag.Conformance;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Channels.Tests;

/// <summary>
/// The connections of long-lived channels (FR-CH-007) on a clock the test moves: how long a channel that cannot connect
/// waits, that another host can take it meanwhile, that a connection that is well is left alone, and that stopping closes it.
/// </summary>
[Trait("Category", "Component")]
public sealed class ChannelRuntimeTests(ChannelsApiHost host) : IClassFixture<ChannelsApiHost>
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ChannelRuntimeService Runtime(params object[] more) => ActivatorUtilities.CreateInstance<ChannelRuntimeService>(host.Host.App.Services,
        [Options.Create(new ChannelRuntimeOptions { Backoff = TimeSpan.FromSeconds(2), MaximumBackoff = TimeSpan.FromSeconds(5), PollInterval = TimeSpan.FromMilliseconds(50) }), .. more]);

    private static async Task<JsonElement> RuntimeOfAsync(Client.PrismRagClient owner, string channel)
    {
        var (status, runtime) = await ChannelsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/channels/{channel}/runtime");
        status.Should().Be(HttpStatusCode.OK);
        return runtime;
    }

    private static async Task DisableAsync(Client.PrismRagClient owner, string channel) =>
        (await ChannelsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/channels/{channel}:disable")).Status.Should().Be(HttpStatusCode.OK);

    [Fact]
    public async Task A_channel_that_cannot_connect__waits_twice_as_long_each_time_up_to_the_maximum__and_another_host_can_take_it()
    {
        using var owner = await host.OwnerAsync();
        var channel = await host.ChannelAsync(owner, FakeChatChannel.LiveId);
        var runtime = Runtime(_clock);
        var waits = new List<double>();
        host.Platform.RefuseConnections = true;
        try
        {
            for (var failure = 0; failure < 4; failure++)
            {
                await runtime.ReconcileAsync(Cancellation);
                var next = (await RuntimeOfAsync(owner, channel)).GetProperty("nextAttemptAt").GetDateTimeOffset();
                waits.Add((next - _clock.GetUtcNow()).TotalSeconds);

                // A look before the wait is over does not try: the next attempt stays where it was.
                _clock.Advance(next - _clock.GetUtcNow() - TimeSpan.FromMilliseconds(1));
                await runtime.ReconcileAsync(Cancellation);
                (await RuntimeOfAsync(owner, channel)).GetProperty("nextAttemptAt").GetDateTimeOffset().Should().Be(next);
                _clock.Advance(TimeSpan.FromMilliseconds(1));
            }
        }
        finally
        {
            host.Platform.RefuseConnections = false;
        }

        var other = Runtime(_clock);
        await other.ReconcileAsync(Cancellation);

        waits.Should().Equal(2, 4, 5, 5);
        other.Connected.Should().Contain(Guid.Parse(channel), "a host that failed to connect gives the channel's lease back");
        (await RuntimeOfAsync(owner, channel)).GetProperty("state").GetString().Should().Be("connected");
        await DisableAsync(owner, channel);
        await other.StopAsync(Cancellation);
    }

    [Fact]
    public async Task A_connection_that_is_well__is_kept_at_every_look__and_stopping_the_host_closes_it_for_another()
    {
        using var owner = await host.OwnerAsync();
        var channels = new[] { await host.ChannelAsync(owner, FakeChatChannel.LiveId), await host.ChannelAsync(owner, FakeChatChannel.LiveId) };
        var open = host.Platform.OpenConnections;
        var first = Runtime(_clock);
        await first.ReconcileAsync(Cancellation);
        var connected = (await RuntimeOfAsync(owner, channels[0])).GetProperty("connectedAt").GetDateTimeOffset();

        _clock.Advance(TimeSpan.FromSeconds(30));
        await first.ReconcileAsync(Cancellation);
        var kept = (await RuntimeOfAsync(owner, channels[0])).GetProperty("connectedAt").GetDateTimeOffset();
        var opened = host.Platform.OpenConnections;
        await first.StopAsync(Cancellation);
        var closed = host.Platform.OpenConnections;
        var second = Runtime(_clock);
        await second.ReconcileAsync(Cancellation);

        kept.Should().Be(connected, "a look at a connection that is well does not make it again");
        (opened - open, closed).Should().Be((2, open));
        second.Connected.Should().Contain(channels.Select(Guid.Parse), "a host that stops gives its channels' leases back");
        foreach (var channel in channels)
        {
            await DisableAsync(owner, channel);
        }

        await second.ReconcileAsync(Cancellation);
        host.Platform.OpenConnections.Should().Be(open, "a disabled channel's connection is closed");
    }

    [Fact]
    public async Task The_service_of_the_host__goes_on_looking__and_connects_a_channel_enabled_later()
    {
        using var owner = await host.OwnerAsync();
        var gate = new RoleGate(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = "channels" }).Build(), HostKind.Worker));
        using var runtime = Runtime(TimeProvider.System, gate);
        await runtime.StartAsync(Cancellation);
        await Task.Delay(200, Cancellation);

        var channel = await host.ChannelAsync(owner, FakeChatChannel.LiveId);

        await Eventually.BecomesTrueAsync(() => Task.FromResult(runtime.Connected.Contains(Guid.Parse(channel))), "the channel is connected at a later look", TimeSpan.FromSeconds(20), cancellationToken: Cancellation);
        await DisableAsync(owner, channel);
        await Eventually.BecomesTrueAsync(() => Task.FromResult(!runtime.Connected.Contains(Guid.Parse(channel))), "the disabled channel is closed at a later look", TimeSpan.FromSeconds(20), cancellationToken: Cancellation);
        await runtime.StopAsync(Cancellation);
    }
}

using Prism.Studio.Plugins.Channels;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Channels.Tests;

/// <summary>T9.6, the role <c>channels</c> (moved from Prism-RAG's channel runtime tests): an enabled channel of a platform that needs a connection is
/// connected under a lease and its runtime says so; a message over the connection is queued like a webhook's; a connection that cannot be made is
/// reconnecting with its error and waits a backoff; a disabled channel's connection is closed.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ChannelConnectionTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_long_lived_channel__is_connected__delivers__and_is_closed_when_disabled()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var app = await rig.ChannelAppAsync("help");
        var polling = await rig.ChannelAsync(app, TelegramChannel.PollingId);
        var webhook = await rig.ChannelAsync(app, TelegramChannel.Id);

        await rig.Connections.ReconcileAsync(Ct);
        rig.Platforms.QueueUpdate(TelegramUpdates.Of(77, "900", "Hello over the connection", "private"));
        var until = DateTimeOffset.UtcNow.AddSeconds(10);
        while (await rig.CountAsync("SELECT count(*) FROM prism_studio.jobs WHERE kind = 'channel.message'") == 0 && DateTimeOffset.UtcNow < until)
        {
            await Task.Delay(50, Ct);
        }

        rig.Connections.Connected.Should().Equal([polling.Id], "a webhook's platform needs no connection");
        (await rig.Store.GetAsync(ChannelRig.Acme, polling.Id, Ct))!.Runtime.State.Should().Be("connected");
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.jobs WHERE kind = 'channel.message'")).Should().Be(1);
        (await rig.Store.GetAsync(ChannelRig.Acme, webhook.Id, Ct))!.Runtime.State.Should().Be("idle");

        await rig.Store.EnableAsync(ChannelRig.Acme, polling.Id, false, Ct);
        await rig.Connections.ReconcileAsync(Ct);

        rig.Connections.Connected.Should().BeEmpty();
        (await rig.CountAsync("SELECT count(*) FROM prism_studio.leases WHERE name LIKE 'channels.connection:%'")).Should().Be(0);
    }

    [Fact]
    public async Task A_connection_that_cannot_be_made__is_reconnecting_with_its_error__and_waits_a_backoff()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var channel = await rig.ChannelAsync(await rig.ChannelAppAsync("help"), TelegramChannel.PollingId, token: "1:" + "wrong");

        await rig.Connections.ReconcileAsync(Ct);
        await rig.Connections.ReconcileAsync(Ct);

        var runtime = (await rig.Store.GetAsync(ChannelRig.Acme, channel.Id, Ct))!.Runtime;
        rig.Connections.Connected.Should().BeEmpty();
        (runtime.State, runtime.LastError).Should().Be(("reconnecting", "Telegram refused the bot token."));
        runtime.NextAttemptAt.Should().BeAfter(DateTimeOffset.UtcNow.AddSeconds(30));
        rig.Platforms.Calls.Count(c => c == "telegram.getMe").Should().Be(0, "the platform refused the token before any method ran");
    }

    [Fact]
    public async Task Two_instances_of_the_role__do_not_both_connect_a_channel__and_stopping_one_leaves_it_to_the_other()
    {
        await using var rig = await ChannelRig.CreateAsync(postgres);
        var channel = await rig.ChannelAsync(await rig.ChannelAppAsync("help"), TelegramChannel.PollingId);
        var other = rig.SecondInstance();

        await rig.Connections.ReconcileAsync(Ct);
        await other.ReconcileAsync(Ct);
        (rig.Connections.Connected.Count + other.Connected.Count).Should().Be(1);

        await rig.Connections.StopAsync(Ct);
        await other.ReconcileAsync(Ct);

        other.Connected.Should().Equal([channel.Id]);
        await other.StopAsync(Ct);
    }
}

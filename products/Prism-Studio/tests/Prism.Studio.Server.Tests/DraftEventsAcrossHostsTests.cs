using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Design.Designs;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>A draft's events reach the editors on every host (T5.6, across hosts): each host tells its own streams at once and the others through
/// PostgreSQL's notifications, and a host's own notifications are not delivered to it twice.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DraftEventsAcrossHostsTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<DraftEvent?> NextAsync(ChannelReader<DraftEvent> reader, TimeSpan within)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(within);
        try
        {
            return await reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            return null;
        }
    }

    [Fact]
    public async Task An_event_published_on_one_host_reaches_the_streams_of_another_and_each_host_tells_its_own_once()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var source = rig.App.Services.GetRequiredService<StudioDataSource>();
        var (one, two) = (new DraftEvents(source), new DraftEvents(source));
        using var listenOne = new DraftEventListener(one, NullLogger<DraftEventListener>.Instance, TimeProvider.System, source);
        using var listenTwo = new DraftEventListener(two, NullLogger<DraftEventListener>.Instance, TimeProvider.System, source);
        await listenOne.StartAsync(Ct);
        await listenTwo.StartAsync(Ct);
        await Task.WhenAll(listenOne.Listening, listenTwo.Listening).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var design = Guid.NewGuid();
        var (onOne, closeOne) = one.Subscribe(design);
        var (onTwo, closeTwo) = two.Subscribe(design);
        var (elsewhere, closeElsewhere) = two.Subscribe(Guid.NewGuid());

        await one.PublishAsync(design, new DraftEvent("draft.saved", new { revision = 3 }), Ct);

        var here = await NextAsync(onOne, TimeSpan.FromSeconds(5));
        here!.Type.Should().Be("draft.saved");
        var there = await NextAsync(onTwo, TimeSpan.FromSeconds(10));
        there.Should().NotBeNull("the other host hears of it through the notification");
        there!.Type.Should().Be("draft.saved");
        ((JsonElement)there.Data).GetProperty("revision").GetInt32().Should().Be(3);
        (await NextAsync(onOne, TimeSpan.FromSeconds(2))).Should().BeNull("a host's own notification is not delivered to it again");
        (await NextAsync(elsewhere, TimeSpan.FromMilliseconds(200))).Should().BeNull("another design's streams hear nothing");

        // What is not a notice of a draft, or is this host's own, is left out.
        two.Received("{\"Origin\":\"" + two.Origin + "\",\"Design\":\"" + design + "\",\"Type\":\"draft.saved\",\"Data\":{}}");
        two.Received("{\"Origin\":\"" + Guid.NewGuid() + "\",\"Design\":\"" + design + "\",\"Type\":\"\",\"Data\":{}}");
        (await NextAsync(onTwo, TimeSpan.FromMilliseconds(200))).Should().BeNull();
        closeOne.Dispose();
        closeTwo.Dispose();
        closeElsewhere.Dispose();
        await listenOne.StopAsync(Ct);
        await listenTwo.StopAsync(Ct);
    }

    [Fact]
    public async Task A_host_without_a_database_tells_only_its_own_streams()
    {
        var events = new DraftEvents();
        using var listener = new DraftEventListener(events, NullLogger<DraftEventListener>.Instance, TimeProvider.System);
        await listener.StartAsync(Ct);
        await listener.Listening.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var design = Guid.NewGuid();
        var (reader, close) = events.Subscribe(design);

        await events.PublishAsync(design, new DraftEvent("draft.unlocked", new { by = "x" }), Ct);

        (await NextAsync(reader, TimeSpan.FromSeconds(2)))!.Type.Should().Be("draft.unlocked");
        close.Dispose();
        await listener.StopAsync(Ct);
    }
}

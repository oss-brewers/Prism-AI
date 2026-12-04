using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Connectors.Application;
using PrismRag.Infrastructure.Hosting;

namespace PrismRag.Connectors.Tests;

/// <summary>
/// The sync scheduler (FR-CON-003) on a fake clock: a due link is scheduled once and its next time moved on, a paused
/// source is skipped, two schedulers schedule a link once, and a cron schedule keeps its time zone.
/// </summary>
[Trait("Category", "Component")]
public sealed class SyncSchedulerTests(ConnectorsApiHost host) : IClassFixture<ConnectorsApiHost>
{
    private SyncScheduler Scheduler(TimeProvider clock) => ActivatorUtilities.CreateInstance<SyncScheduler>(host.Host.App.Services, clock);

    private static async Task<DateTimeOffset?> NextSyncAsync(Client.PrismRagClient owner, string source, string link)
    {
        var (_, links) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/data-sources/{source}/links");
        var found = links.EnumerateArray().Single(candidate => candidate.GetProperty("id").GetString() == link);
        return found.TryGetProperty("nextSyncAt", out var next) && next.ValueKind == System.Text.Json.JsonValueKind.String ? next.GetDateTimeOffset() : null;
    }

    private async Task<(string Source, string Link)> LinkedAsync(Client.PrismRagClient owner, string schedule = "1d", string? timeZone = null)
    {
        var prefix = ConnectorsApiHost.Prefix();
        host.Add(prefix, 1);
        var dataset = await ConnectorsApiHost.DatasetAsync(owner);
        var source = await ConnectorsApiHost.DataSourceAsync(owner, new { prefix });
        var (status, link) = await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}/links", new { dataset, schedule, timeZone, pruneSchedule = "30d" });
        status.Should().Be(HttpStatusCode.Created, link.ToString());
        var id = link.GetProperty("id").GetString()!;
        await ConnectorsApiHost.RunsAsync(owner, source, id, 1);
        return (source, id);
    }

    [Fact]
    public async Task A_due_link__is_scheduled_once__and_its_next_sync_moved_on()
    {
        using var owner = await host.OwnerAsync();
        var (source, link) = await LinkedAsync(owner);
        var next = (await NextSyncAsync(owner, source, link))!.Value;
        var clock = new FakeTimeProvider(next.AddMinutes(1));
        var scheduler = Scheduler(clock);

        var first = await scheduler.TickAsync(TestContext.Current.CancellationToken);
        var second = await scheduler.TickAsync(TestContext.Current.CancellationToken);
        var runs = await ConnectorsApiHost.RunsAsync(owner, source, link, 2);

        first.Should().Contain(Guid.Parse(link));
        second.Should().NotContain(Guid.Parse(link), "its next sync is a day on");
        (await NextSyncAsync(owner, source, link)).Should().Be(clock.GetUtcNow().AddDays(1));
        runs.GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task A_due_prune__is_scheduled__and_its_next_time_moved_on()
    {
        using var owner = await host.OwnerAsync();
        var (_, link) = await LinkedAsync(owner);
        var sql = $"SELECT next_prune_at FROM data_source_links WHERE id = '{link}'";
        var before = new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await host.ScalarAsync(sql))!, DateTimeKind.Utc));
        var clock = new FakeTimeProvider(before.AddMinutes(1));

        var scheduled = await Scheduler(clock).TickAsync(TestContext.Current.CancellationToken);
        var after = new DateTimeOffset(DateTime.SpecifyKind((DateTime)(await host.ScalarAsync(sql))!, DateTimeKind.Utc));

        scheduled.Should().Contain(Guid.Parse(link));
        after.Should().Be(clock.GetUtcNow().AddDays(30));
    }

    [Fact]
    public async Task A_host_without_the_scheduler_role__does_not_look_for_due_links()
    {
        var gate = new RoleGate(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = "sync" }).Build(), HostKind.Worker));
        using var scheduler = ActivatorUtilities.CreateInstance<SyncScheduler>(host.Host.App.Services, TimeProvider.System, gate);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);

        await scheduler.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        scheduler.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue("the host does not hold the scheduler role, so it ends at once");
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_paused_source__is_skipped_until_it_is_resumed()
    {
        using var owner = await host.OwnerAsync();
        var (source, link) = await LinkedAsync(owner);
        var next = (await NextSyncAsync(owner, source, link))!.Value;
        var scheduler = Scheduler(new FakeTimeProvider(next.AddMinutes(1)));
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}:pause");

        var paused = await scheduler.TickAsync(TestContext.Current.CancellationToken);
        await ConnectorsApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/data-sources/{source}:resume");
        var resumed = await scheduler.TickAsync(TestContext.Current.CancellationToken);

        paused.Should().NotContain(Guid.Parse(link));
        resumed.Should().Contain(Guid.Parse(link), "a resumed source syncs what fell due while it was paused");
    }

    [Fact]
    public async Task Two_schedulers_looking_at_once__schedule_a_link_once()
    {
        using var owner = await host.OwnerAsync();
        var (source, link) = await LinkedAsync(owner);
        var next = (await NextSyncAsync(owner, source, link))!.Value;
        var clock = new FakeTimeProvider(next.AddMinutes(1));

        var looks = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => Scheduler(clock).TickAsync(TestContext.Current.CancellationToken))));

        looks.SelectMany(look => look).Count(scheduled => scheduled == Guid.Parse(link)).Should().Be(1);
    }

    [Fact]
    public async Task A_cron_schedule__runs_at_its_hour_in_its_time_zone()
    {
        using var owner = await host.OwnerAsync();
        var (source, link) = await LinkedAsync(owner, "0 6 * * *", "Europe/London");
        var next = (await NextSyncAsync(owner, source, link))!.Value;
        var london = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        var clock = new FakeTimeProvider(next.AddMinutes(1));

        var scheduled = await Scheduler(clock).TickAsync(TestContext.Current.CancellationToken);
        var after = (await NextSyncAsync(owner, source, link))!.Value;

        TimeZoneInfo.ConvertTime(next, london).TimeOfDay.Should().Be(TimeSpan.FromHours(6));
        scheduled.Should().Contain(Guid.Parse(link));
        TimeZoneInfo.ConvertTime(after, london).TimeOfDay.Should().Be(TimeSpan.FromHours(6));
        (after - next).Should().BeCloseTo(TimeSpan.FromDays(1), TimeSpan.FromHours(1), "the next day at six, an hour either way when the clocks change");
    }
}

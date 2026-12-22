using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Agents.Domain;
using PrismRag.Client;
using PrismRag.Infrastructure.Hosting;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Tests;

/// <summary>
/// When a schedule runs (FR-AGT-052): its next time in its time zone, through the daylight-saving changes, which the
/// runner relies on.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ScheduleTimeTests
{
    private static AgentSchedule Schedule(string cron, string timeZone)
    {
        var schedule = new AgentSchedule(Guid.CreateVersion7(), WorkspaceId.New(), AgentId.New(), UserId.New(), DateTimeOffset.UnixEpoch);
        schedule.Set(cron, timeZone, null, null, MissedRunPolicies.Skip, enabled: true, next: null, DateTimeOffset.UnixEpoch);
        return schedule;
    }

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void A_time_of_day__is_read_in_the_schedule_s_zone__summer_and_winter()
    {
        var nine = Schedule("0 9 * * *", "Europe/London");

        AgentSchedules.NextAfter(nine, Utc(2027, 1, 10, 12)).Should().Be(Utc(2027, 1, 11, 9), "09:00 GMT is 09:00 UTC");
        AgentSchedules.NextAfter(nine, Utc(2027, 7, 10, 12)).Should().Be(Utc(2027, 7, 11, 8), "09:00 BST is 08:00 UTC");
        AgentSchedules.NextAfter(Schedule("0 9 * * *", "UTC"), Utc(2027, 7, 10, 12)).Should().Be(Utc(2027, 7, 11, 9));
        AgentSchedules.NextAfter(Schedule("0 9 * * *", "America/New_York"), Utc(2027, 1, 10, 12))!.Value.Offset.Should().Be(TimeSpan.Zero, "times are stored in UTC");
    }

    [Fact]
    public void A_time_the_clocks_skip__runs_when_they_go_forward__and_one_they_repeat__runs_once()
    {
        var halfPastOne = Schedule("30 1 * * *", "Europe/London");

        // On 28 March 2027 the clocks go from 01:00 GMT to 02:00 BST: 01:30 does not happen, and the run is at 02:00 BST.
        AgentSchedules.NextAfter(halfPastOne, Utc(2027, 3, 27, 12)).Should().Be(Utc(2027, 3, 28, 1));

        // On 31 October 2027 01:30 happens twice, at 00:30 and 01:30 UTC: the schedule runs at the first only.
        var first = AgentSchedules.NextAfter(halfPastOne, Utc(2027, 10, 30, 12))!.Value;
        first.Should().Be(Utc(2027, 10, 31, 0, 30));
        AgentSchedules.NextAfter(halfPastOne, first)!.Value.Should().Be(Utc(2027, 11, 1, 1, 30));
    }

    [Fact]
    public void An_expression_or_a_zone_that_cannot_be_read__is_refused_with_the_field()
    {
        var both = AgentSchedules.Parse("every day", "Mars/Olympus");
        var none = AgentSchedules.Parse("*/5 * * * *", null);

        ((SharedKernel.ValidationError)both.Error).Errors.Keys.Should().BeEquivalentTo("cron", "timeZone");
        none.Value.Zone.Should().Be(TimeZoneInfo.Utc);
        AgentSchedules.NextAfter(Schedule("bad", "UTC"), DateTimeOffset.UnixEpoch).Should().BeNull();
    }
}

/// <summary>
/// The schedule runner (FR-AGT-052) on a fake clock, against the API: a due schedule starts a run of the published
/// agent within the poll interval and moves on; a disabled one does not run; a missed run is skipped or run once as the
/// schedule says; a host without the scheduler role does not look; and the routes check what they are given.
/// </summary>
[Trait("Category", "Component")]
[Collection(AgentsDatabaseCollection.Name)]
public sealed class ScheduleRunnerTests(AgentsHost fixture) : IClassFixture<AgentsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ScheduleRunner Runner(TimeProvider clock) => ActivatorUtilities.CreateInstance<ScheduleRunner>(fixture.Host.App.Services, clock);

    private static async Task<(string Agent, JsonElement Schedule)> ScheduledAsync(PrismRagClient owner, object settings)
    {
        var agent = await AgentsHost.PublishedAgentAsync(owner, RunCanvases.Saying("on time"));
        var (status, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/schedules", settings);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return (agent, body.Clone());
    }

    private static async Task<JsonElement> ReadAsync(PrismRagClient owner, string agent, JsonElement schedule)
    {
        var (_, body, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/schedules/{Id(schedule)}");
        return body;
    }

    private static string Id(JsonElement schedule) => schedule.GetProperty("id").GetString()!;

    private static DateTimeOffset Next(JsonElement schedule) => schedule.GetProperty("nextRunAt").GetDateTimeOffset();

    [Fact]
    public async Task A_due_schedule__starts_a_run_of_the_published_agent_within_a_minute__once__and_moves_on()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, schedule) = await ScheduledAsync(owner, new { cron = "0 9 * * *", timeZone = "Europe/London", query = "the morning report" });
        var due = Next(schedule);
        var clock = new FakeTimeProvider(due.AddSeconds(30));
        var runner = Runner(clock);

        var (started, _) = await runner.TickAsync(Cancellation);
        var (again, _) = await runner.TickAsync(Cancellation);
        var after = await ReadAsync(owner, agent, schedule);
        var run = after.GetProperty("lastRunId").GetString()!;
        var finished = await AgentsHost.UntilStatusAsync(owner, agent, run, "succeeded", "failed");

        started.Should().Contain(Guid.Parse(Id(schedule)));
        again.Should().NotContain(Guid.Parse(Id(schedule)), "it runs next the following day");
        Next(after).Should().Be(due.AddDays(1));
        after.GetProperty("lastRunAt").GetDateTimeOffset().Should().BeCloseTo(due, TimeSpan.FromSeconds(60), "a run starts within a minute of its time");
        after.GetProperty("lastError").ValueKind.Should().Be(JsonValueKind.Null);
        (finished.GetProperty("status").GetString(), finished.GetProperty("content").GetString()).Should().Be(("succeeded", "on time"));
    }

    [Fact]
    public async Task A_disabled_schedule__has_no_next_time__and_is_not_run__until_it_is_enabled()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, schedule) = await ScheduledAsync(owner, new { cron = "*/5 * * * *", enabled = false });
        var runner = Runner(new FakeTimeProvider(TimeProvider.System.GetUtcNow().AddDays(400)));

        var (started, skipped) = await runner.TickAsync(Cancellation);
        var (status, enabled, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/schedules/{Id(schedule)}", new { cron = "*/5 * * * *", enabled = true });

        schedule.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null, "a disabled schedule has no next time");
        started.Concat(skipped).Should().NotContain(Guid.Parse(Id(schedule)));
        status.Should().Be(HttpStatusCode.OK);
        Next(enabled).Should().BeAfter(TimeProvider.System.GetUtcNow().AddMinutes(-1)).And.BeBefore(TimeProvider.System.GetUtcNow().AddMinutes(6));
    }

    [Fact]
    public async Task A_run_missed_while_no_scheduler_ran__is_skipped__by_default()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, schedule) = await ScheduledAsync(owner, new { cron = "0 6 * * *" });
        var late = Next(schedule).AddHours(3);

        var (started, skipped) = await Runner(new FakeTimeProvider(late)).TickAsync(Cancellation);
        var after = await ReadAsync(owner, agent, schedule);

        skipped.Should().Contain(Guid.Parse(Id(schedule)));
        started.Should().NotContain(Guid.Parse(Id(schedule)));
        after.GetProperty("lastRunId").ValueKind.Should().Be(JsonValueKind.Null, "nothing ran");
        after.GetProperty("lastError").GetString().Should().Contain("missed and skipped");
        Next(after).Should().Be(Next(schedule).AddDays(1));
    }

    [Fact]
    public async Task Runs_missed_while_no_scheduler_ran__are_made_up_once__with_run_once()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, schedule) = await ScheduledAsync(owner, new { cron = "0 6 * * *", missedRunPolicy = "run_once" });
        var runner = Runner(new FakeTimeProvider(Next(schedule).AddDays(3).AddHours(1)));

        var (started, _) = await runner.TickAsync(Cancellation);
        var (again, _) = await runner.TickAsync(Cancellation);
        var after = await ReadAsync(owner, agent, schedule);

        started.Should().Contain(Guid.Parse(Id(schedule)));
        again.Should().NotContain(Guid.Parse(Id(schedule)), "three missed days make one run");
        after.GetProperty("lastRunId").GetString().Should().NotBeNullOrEmpty();
        Next(after).Should().Be(Next(schedule).AddDays(4));
        await AgentsHost.UntilStatusAsync(owner, agent, after.GetProperty("lastRunId").GetString()!, "succeeded", "failed");
    }

    [Fact]
    public async Task A_host_without_the_scheduler_role__does_not_look_for_due_schedules()
    {
        var gate = new RoleGate(HostRoleOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [HostRoleOptions.Setting] = "sync" }).Build(), HostKind.Worker));
        using var runner = ActivatorUtilities.CreateInstance<ScheduleRunner>(fixture.Host.App.Services, TimeProvider.System, gate);

        await runner.StartAsync(Cancellation);

        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        runner.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue("the host does not hold the scheduler role, so it ends at once");
        await runner.StopAsync(Cancellation);
    }

    [Fact]
    public async Task The_routes__check_the_expression__the_zone__the_policy_and_the_fields__and_list_update_and_delete()
    {
        using var owner = await fixture.OwnerAsync();
        var (agent, schedule) = await ScheduledAsync(owner, new { cron = "15 8 * * 1-5", timeZone = "America/New_York", inputs = new { region = "east" } });

        var (invalid, invalidBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/schedules", new { cron = "soon", timeZone = "Nowhere/Place", missedRunPolicy = "always", inputs = new[] { 1 } });
        var (_, list, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/schedules");
        var (updated, updatedBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/schedules/{Id(schedule)}", new { cron = "0 12 * * *", missedRunPolicy = "run_once" });
        var (deleted, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/schedules/{Id(schedule)}");
        var (gone, goneBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/schedules/{Id(schedule)}");
        var (missingUpdate, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/schedules/{Id(schedule)}", new { cron = "0 12 * * *" });
        var (missingDelete, _, _) = await AgentsHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/agents/{agent}/schedules/{Id(schedule)}");
        using var member = await fixture.MemberAsync("viewer");
        var (hidden, _, _) = await AgentsHost.SendAsync(member, HttpMethod.Get, $"api/v1/agents/{agent}/schedules");

        schedule.GetProperty("inputs").GetProperty("region").GetString().Should().Be("east");
        schedule.GetProperty("missedRunPolicy").GetString().Should().Be("skip");
        var local = TimeZoneInfo.ConvertTime(Next(schedule), TimeZoneInfo.FindSystemTimeZoneById("America/New_York"));
        (local.Hour, local.Minute, local.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).Should().Be((8, 15, true));
        (invalid, invalidBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.BadRequest, AgentsErrors.ScheduleInvalid));
        invalidBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Should().BeEquivalentTo("cron", "timeZone", "missedRunPolicy", "inputs");
        var (longQuery, longQueryBody, _) = await AgentsHost.SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/schedules", new { cron = "0 9 * * *", query = new string('q', AgentSchedulesLimits.MaximumQueryLength + 1) });
        (longQuery, longQueryBody.GetProperty("errors").EnumerateObject().Select(field => field.Name).Single()).Should().Be((HttpStatusCode.BadRequest, "query"));
        list.EnumerateArray().Select(found => found.GetProperty("id").GetString()).Should().Equal(Id(schedule));
        (updated, updatedBody.GetProperty("cron").GetString(), updatedBody.GetProperty("timeZone").GetString(), updatedBody.GetProperty("missedRunPolicy").GetString()).Should().Be((HttpStatusCode.OK, "0 12 * * *", "UTC", "run_once"));
        (deleted, gone, goneBody.GetProperty("code").GetString()).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NotFound, AgentsErrors.ScheduleNotFound));
        (missingUpdate, missingDelete).Should().Be((HttpStatusCode.NotFound, HttpStatusCode.NotFound));
        hidden.Should().Be(HttpStatusCode.NotFound, "a viewer does not see another's private agent, nor its schedules");
    }
}

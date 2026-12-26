using PrismRag.Abstractions.Models;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Operations;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.Models.Infrastructure;
using PrismRag.Models.Usage;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.Models.Tests.ModelsHost;

namespace PrismRag.Models.Tests;

/// <summary>Writing and reading usage rows against the host's database.</summary>
internal static class UsageKit
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static UsageRecord Record(WorkspaceId workspace, string feature, DateTimeOffset at, long input = 10, long output = 5, UsageOutcome outcome = UsageOutcome.Succeeded, string model = "scripted-chat", UserId? user = null) => new()
    {
        Workspace = workspace,
        User = user,
        Kind = UsageKind.Chat,
        Provider = "scripted",
        Instance = "main",
        Model = model,
        Source = feature,
        OccurredAt = at,
        InputTokens = input,
        OutputTokens = output,
        Duration = TimeSpan.FromMilliseconds(40),
        Outcome = outcome,
    };

    public static DatabaseUsageSink Sink(ModelsHost fixture) => new(fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>());

    public static async Task<List<T>> ReadAsync<T>(ModelsHost fixture, WorkspaceId workspace, Func<ModelsDbContext, IQueryable<T>> query)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var opened = WorkspaceScope.Begin(workspace);
        return await query(scope.ServiceProvider.GetRequiredService<ModelsDbContext>()).ToListAsync(Cancellation);
    }

    public static async Task<WorkspaceId> WorkspaceAsync(ModelsHost fixture)
    {
        using var owner = await fixture.SignedInAsync(ModelsHost.Email);
        var created = await owner.V1.Workspaces.PostAsync(new PrismRag.Client.Generated.Models.CreateWorkspaceRequest { Name = $"Usage {IdFactory.System.NewGuid():N}" }, cancellationToken: Cancellation);
        return WorkspaceId.Parse(created!.Id!);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class DatabaseUsageSinkTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    [Fact]
    public async Task A_batch__is_inserted()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var feature = $"sink-{IdFactory.System.NewGuid():N}";
        var now = TimeProvider.System.GetUtcNow();

        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(workspace, feature, now), UsageKit.Record(workspace, feature, now, outcome: UsageOutcome.Failed)], UsageKit.Cancellation);

        var rows = await UsageKit.ReadAsync(fixture, workspace, context => context.UsageEvents.Where(row => row.Feature == feature));
        rows.Should().HaveCount(2);
        rows.Select(row => row.Outcome).Should().BeEquivalentTo("succeeded", "failed");
        rows.Should().OnlyContain(row => row.Provider == "scripted" && row.Instance == "main" && row.Model == "scripted-chat" && row.DurationMs == 40);
    }

    [Fact]
    public async Task Each_workspaces_records__are_written_in_its_own_scope_and_seen_only_there()
    {
        var team = WorkspaceId.Parse(fixture.Team);
        var other = await UsageKit.WorkspaceAsync(fixture);
        var feature = $"scope-{IdFactory.System.NewGuid():N}";
        var now = TimeProvider.System.GetUtcNow();

        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(team, feature, now), UsageKit.Record(other, feature, now), UsageKit.Record(other, feature, now)], UsageKit.Cancellation);

        (await UsageKit.ReadAsync(fixture, team, context => context.UsageEvents.Where(row => row.Feature == feature))).Should().ContainSingle();
        (await UsageKit.ReadAsync(fixture, other, context => context.UsageEvents.Where(row => row.Feature == feature))).Should().HaveCount(2).And.OnlyContain(row => row.WorkspaceId == other);
    }

    [Fact]
    public async Task The_records_of_a_workspace_whose_deletion_was_requested__are_dropped__and_the_others_written()
    {
        var team = WorkspaceId.Parse(fixture.Team);
        var deleted = await UsageKit.WorkspaceAsync(fixture);
        var feature = $"deleted-{IdFactory.System.NewGuid():N}";
        var now = TimeProvider.System.GetUtcNow();
        var sink = new DatabaseUsageSink(fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(), workspaces: new DeletionRequestedDirectory(deleted));

        await sink.WriteAsync([UsageKit.Record(team, feature, now), UsageKit.Record(deleted, feature, now)], UsageKit.Cancellation);

        (await UsageKit.ReadAsync(fixture, team, context => context.UsageEvents.Where(row => row.Feature == feature))).Should().ContainSingle();
        (await UsageKit.ReadAsync(fixture, deleted, context => context.UsageEvents.Where(row => row.Feature == feature))).Should().BeEmpty("a flush that comes after the deletion writes nothing for it");
    }

    [Fact]
    public async Task A_large_batch__is_written_in_chunks()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var feature = $"large-{IdFactory.System.NewGuid():N}";
        var now = TimeProvider.System.GetUtcNow();

        await UsageKit.Sink(fixture).WriteAsync([.. Enumerable.Range(0, DatabaseUsageSink.ChunkSize * 2 + 7).Select(index => UsageKit.Record(workspace, feature, now.AddMilliseconds(index)))], UsageKit.Cancellation);

        (await UsageKit.ReadAsync(fixture, workspace, context => context.UsageEvents.Where(row => row.Feature == feature))).Should().HaveCount(DatabaseUsageSink.ChunkSize * 2 + 7);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class UsageRollupJobTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static readonly DateTimeOffset _today = new(TimeProvider.System.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);

    private UsageRollup Rollup(DateTimeOffset now) => new(
        fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(),
        fixture.Host.App.Services.GetRequiredService<SystemScope>(),
        new FakeTimeProvider(now));

    private Task<List<UsageDailyRow>> DailyAsync(WorkspaceId workspace, string feature) =>
        UsageKit.ReadAsync(fixture, workspace, context => context.UsageDaily.Where(row => row.Feature == feature).OrderBy(row => row.Day));

    [Fact]
    public async Task Yesterday_and_today__are_summed_by_day()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var feature = $"rollup-{IdFactory.System.NewGuid():N}";
        await UsageKit.Sink(fixture).WriteAsync(
            [
                UsageKit.Record(workspace, feature, _today.AddHours(-3), input: 10, output: 1),
                UsageKit.Record(workspace, feature, _today.AddHours(1), input: 20, output: 2),
                UsageKit.Record(workspace, feature, _today.AddHours(2), input: 30, output: 3, outcome: UsageOutcome.Failed),
            ],
            UsageKit.Cancellation);

        await Rollup(_today.AddHours(12)).RunAsync(UsageKit.Cancellation);

        var daily = await DailyAsync(workspace, feature);
        daily.Should().HaveCount(2);
        daily[0].Day.Should().Be(DateOnly.FromDateTime(_today.AddDays(-1).UtcDateTime));
        daily[0].InputTokens.Should().Be(10);
        daily[1].Calls.Should().Be(2);
        daily[1].Failures.Should().Be(1);
        daily[1].InputTokens.Should().Be(50);
        daily[1].OutputTokens.Should().Be(5);
        daily[1].Instance.Should().Be("main");
    }

    [Fact]
    public async Task A_rerun__counts_nothing_twice__and_a_late_event_for_yesterday_is_counted_by_the_next_run()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var feature = $"rerun-{IdFactory.System.NewGuid():N}";
        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(workspace, feature, _today.AddHours(-2), input: 7)], UsageKit.Cancellation);
        var rollup = Rollup(_today.AddHours(6));

        await rollup.RunAsync(UsageKit.Cancellation);
        await rollup.RunAsync(UsageKit.Cancellation);
        var once = await DailyAsync(workspace, feature);
        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(workspace, feature, _today.AddHours(-1), input: 3)], UsageKit.Cancellation);
        await rollup.RunAsync(UsageKit.Cancellation);
        var late = await DailyAsync(workspace, feature);

        once.Should().ContainSingle().Which.InputTokens.Should().Be(7);
        late.Should().ContainSingle().Which.InputTokens.Should().Be(10, "the closed day is counted again with its late event");
        late.Single().Calls.Should().Be(2);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class UsageReportTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static readonly DateOnly _today = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime);

    private static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task The_totals__equal_the_sum_of_a_controlled_run_of_scripted_calls()
    {
        using var owner = await fixture.OwnerAsync();
        var instance = await InstanceAsync(owner);
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var feature = $"report-{IdFactory.System.NewGuid():N}";
        var before = fixture.Usage.Records.Count;
        const int Calls = 5;

        // Calls through the resolver in the team workspace; their records, as the gateway wrote them, go to a workspace of their own.
        await Resolution.InAsync(fixture, WorkspaceId.Parse(fixture.Team), async resolver =>
        {
            using var client = await resolver.GetChatClientAsync(Resolution.Reference(instance, ScriptedModelProvider.ChatModel), new ModelUse(feature), UsageKit.Cancellation);
            var scripted = client.GetService<ScriptedChatClient>()!;
            for (var call = 0; call < Calls; call++)
            {
                scripted.Reply($"Answer number {call}.");
                await client.GetResponseAsync($"Question number {call}?", cancellationToken: UsageKit.Cancellation);
            }

            return true;
        });
        await Eventually.BecomesTrueAsync(() => Task.FromResult(fixture.Usage.Records.Count(record => record.Source == feature) == Calls), "every call is metered", cancellationToken: UsageKit.Cancellation);
        var recorded = fixture.Usage.Records.Skip(before).Where(record => record.Source == feature).Select(record => record with { Workspace = workspace }).ToList();
        await UsageKit.Sink(fixture).WriteAsync(recorded, UsageKit.Cancellation);
        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());

        var report = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage");

        report.Totals.Calls.Should().Be(Calls);
        report.Totals.InputTokens.Should().Be(recorded.Sum(record => record.InputTokens));
        report.Totals.OutputTokens.Should().Be(recorded.Sum(record => record.OutputTokens));
        report.Lines.Should().ContainSingle().Which.Model.Should().Be(ScriptedModelProvider.ChatModel);
        report.From.Should().Be(_today.AddDays(-29));
        report.To.Should().Be(_today);
    }

    [Fact]
    public async Task The_report__filters_by_date_feature_and_model__and_reads_days_before_the_kept_events_from_the_roll_up()
    {
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var now = TimeProvider.System.GetUtcNow();
        await UsageKit.Sink(fixture).WriteAsync(
            [
                UsageKit.Record(workspace, "chat", now, input: 1),
                UsageKit.Record(workspace, "chat", now.AddDays(-3), input: 2),
                UsageKit.Record(workspace, "ingestion.embed", now, input: 4, model: "scripted-embed"),
            ],
            UsageKit.Cancellation);
        var longAgo = _today.AddYears(-2);
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(workspace))
        {
            var context = scope.ServiceProvider.GetRequiredService<ModelsDbContext>();
            context.UsageDaily.Add(new UsageDailyRow { WorkspaceId = workspace, Day = longAgo, Kind = "chat", Feature = "chat", Provider = "scripted", Instance = "main", Model = "scripted-chat", Calls = 9, InputTokens = 900, UpdatedAt = now });
            await context.SaveChangesAsync(UsageKit.Cancellation);
        }

        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());
        var today = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?from={Day(_today)}&to={Day(_today)}");
        var chat = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?feature=chat");
        var embed = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?model=scripted-embed");
        var archived = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?from={Day(longAgo)}&to={Day(longAgo.AddDays(1))}");
        using var backwards = await SendRawAsync(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?from={Day(_today)}&to={Day(_today.AddDays(-1))}");

        today.Totals.InputTokens.Should().Be(5);
        chat.Totals.InputTokens.Should().Be(3);
        chat.Lines.Should().HaveCount(2, "one line a day");
        embed.Totals.InputTokens.Should().Be(4);
        archived.Totals.Calls.Should().Be(9);
        archived.Totals.InputTokens.Should().Be(900);
        backwards.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await backwards.Content.ReadAsStringAsync(UsageKit.Cancellation)).Should().Contain(UsageErrorCodes.RangeInvalid);
    }

    [Fact]
    public async Task The_export__is_CSV_with_a_header_and_a_line_per_report_line()
    {
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var user = UserId.New(IdFactory.System);
        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(workspace, "=chat,odd", TimeProvider.System.GetUtcNow(), input: 3, output: 4, user: user)], UsageKit.Cancellation);
        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());

        using var response = await SendRawAsync(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage/export");
        var csv = await response.Content.ReadAsStringAsync(UsageKit.Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var lines = csv.TrimEnd('\n').Split('\n');
        lines[0].Should().Be(UsageCsv.Header);
        lines.Should().HaveCount(2);
        lines[1].Should().StartWith($"{Day(_today)},\"'=chat,odd\",scripted,main,scripted-chat,{user.Value},1,0,3,4,0,0,40");
    }

    [Fact]
    public async Task Only_owners_and_admins__see_the_usage()
    {
        using var viewer = await fixture.MemberAsync("viewer");
        using var admin = await fixture.MemberAsync("admin");

        using var refused = await SendRawAsync(viewer, HttpMethod.Get, $"api/v1/workspaces/{fixture.Team}/usage");
        using var exported = await SendRawAsync(viewer, HttpMethod.Get, $"api/v1/workspaces/{fixture.Team}/usage/export");
        using var allowed = await SendRawAsync(admin, HttpMethod.Get, $"api/v1/workspaces/{fixture.Team}/usage");

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        exported.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}

[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class UsageRollupServiceTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static readonly HostRoleOptions _scheduler = HostRoleOptions.FromConfiguration(new ConfigurationBuilder().Build(), HostKind.Worker);

    private UsageRollupService Service(IServiceScopeFactory scopes, HostRoleOptions? roles) => new(
        new UsageRollup(scopes, fixture.Host.App.Services.GetRequiredService<SystemScope>(), TimeProvider.System),
        Microsoft.Extensions.Options.Options.Create(new UsageOptions()),
        TimeProvider.System,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<UsageRollupService>.Instance,
        roles);

    [Fact]
    public async Task On_the_scheduler_role__the_service_rolls_up_when_it_starts()
    {
        var workspace = WorkspaceId.Parse(fixture.Team);
        var feature = $"service-{IdFactory.System.NewGuid():N}";
        await UsageKit.Sink(fixture).WriteAsync([UsageKit.Record(workspace, feature, TimeProvider.System.GetUtcNow())], UsageKit.Cancellation);
        using var service = Service(fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(), _scheduler);

        await service.StartAsync(UsageKit.Cancellation);
        await Eventually.BecomesTrueAsync(
            async () => (await UsageKit.ReadAsync(fixture, workspace, context => context.UsageDaily.Where(row => row.Feature == feature))).Count == 1,
            "the first run rolls up today",
            cancellationToken: UsageKit.Cancellation);
        await service.StopAsync(UsageKit.Cancellation);
    }

    [Fact]
    public async Task A_failed_run__is_logged_and_the_service_goes_on__and_a_host_without_the_role_does_nothing()
    {
        using var failing = Service(new BrokenScopes(), _scheduler);
        using var idle = Service(new BrokenScopes(), roles: null);

        await failing.StartAsync(UsageKit.Cancellation);
        await idle.StartAsync(UsageKit.Cancellation);
        await Task.Delay(100, UsageKit.Cancellation);

        failing.ExecuteTask!.IsCompleted.Should().BeFalse("a failed run waits for the next");
        idle.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue("a host that is not the scheduler rolls nothing up");
        await failing.StopAsync(UsageKit.Cancellation);
    }

    private sealed class BrokenScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("No database.");
    }
}

/// <summary>A directory in which one workspace's deletion was requested.</summary>
file sealed class DeletionRequestedDirectory(WorkspaceId deleted) : IWorkspaceDirectory
{
    public Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WorkspaceId>>([]);

    public Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken) => Task.FromResult(workspace != deleted);
}

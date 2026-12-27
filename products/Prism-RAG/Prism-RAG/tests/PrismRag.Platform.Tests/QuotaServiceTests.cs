using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Identity.Contracts;
using PrismRag.Platform.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The quota service (FR-ADM-007) on PostgreSQL with a fake clock: monthly counters that usage adds to and a new month
/// starts again, a soft limit that warns once a period, and a hard limit that refuses new work with <c>quota.exceeded</c>.
/// </summary>
[Collection(PlatformDatabaseCollection.Name)]
public sealed class QuotaServiceTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task<(PlatformHarness Platform, StateMeasure Measure)> StartAsync(PostgresFixture server)
    {
        var measure = new StateMeasure();
        var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services => services.AddSingleton<IQuotaMeasure>(measure));
        return (platform, measure);
    }

    private static QuotaService Quotas(PlatformHarness platform) => platform.Services.GetRequiredService<QuotaService>();

    private static async Task<QuotaResponse> QuotaAsync(PlatformHarness platform, WorkspaceId workspace, QuotaKind kind) =>
        (await Quotas(platform).GetAsync(workspace, Cancellation)).Quotas.Single(quota => quota.Kind == QuotaKinds.Name(kind));

    private static Task<long> WarningsAsync(PlatformHarness platform, WorkspaceId workspace) =>
        platform.CountAsync($"SELECT count(*) FROM outbox_messages WHERE type = '{QuotaWarningReached.EventType}' AND workspace_id = '{workspace.Value}'");

    [Fact]
    public async Task Counters_accumulate__per_workspace_and_kind()
    {
        var (platform, _) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        var other = WorkspaceId.New();

        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 120, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 30, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.PagesPerMonth, 7, Cancellation);
        await Quotas(platform).RecordAsync(other, QuotaKind.TokensPerMonth, 5, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.Storage, 999, Cancellation);

        (await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth)).Used.Should().Be(150);
        (await QuotaAsync(platform, workspace, QuotaKind.PagesPerMonth)).Used.Should().Be(7);
        (await QuotaAsync(platform, other, QuotaKind.TokensPerMonth)).Used.Should().Be(5);
        (await QuotaAsync(platform, workspace, QuotaKind.Storage)).Used.Should().Be(0, "storage is measured, not counted");
        (await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth)).PeriodStart.Should().Be(new DateOnly(2026, 11, 1));
        (await platform.CountAsync("SET ROLE prismrag_app; SELECT count(*) FROM quota_usage")).Should().Be(0, "row-level security shows the application no workspace's counters without a workspace");
    }

    [Fact]
    public async Task Period_rollover__a_new_month_counts_from_nothing()
    {
        var (platform, _) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 100), Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 100, Cancellation);
        var refused = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);

        platform.Time.Advance(TimeSpan.FromDays(5));
        var nextMonth = await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth);
        var admitted = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);

        refused.IsFailure.Should().BeTrue();
        nextMonth.Used.Should().Be(0);
        nextMonth.PeriodStart.Should().Be(new DateOnly(2026, 12, 1));
        admitted.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Soft_threshold__emits_a_warning_event_once_a_period()
    {
        var (platform, _) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await Quotas(platform).SetAsync(workspace, QuotaKind.PagesPerMonth, new SetQuotaRequest(100, 200), Cancellation);

        await Quotas(platform).RecordAsync(workspace, QuotaKind.PagesPerMonth, 90, Cancellation);
        var below = await WarningsAsync(platform, workspace);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.PagesPerMonth, 20, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.PagesPerMonth, 30, Cancellation);
        var once = await WarningsAsync(platform, workspace);
        var state = (await QuotaAsync(platform, workspace, QuotaKind.PagesPerMonth)).State;
        platform.Time.Advance(TimeSpan.FromDays(31));
        await Quotas(platform).RecordAsync(workspace, QuotaKind.PagesPerMonth, 150, Cancellation);

        below.Should().Be(0);
        once.Should().Be(1, "the soft limit warns once in a month, however often it is passed");
        state.Should().Be("warning");
        (await WarningsAsync(platform, workspace)).Should().Be(2, "a new month warns again");
        (await platform.CountAsync($"SELECT count(*) FROM outbox_messages WHERE type = '{QuotaWarningReached.EventType}' AND payload ->> 'kind' = 'pagesPerMonth' AND (payload ->> 'softLimit')::bigint = 100")).Should().Be(2);
    }

    [Fact]
    public async Task Soft_threshold_of_a_measured_quota__warns_once_until_it_falls_back()
    {
        var (platform, measure) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await Quotas(platform).SetAsync(workspace, QuotaKind.Storage, new SetQuotaRequest(80, 100), Cancellation);

        measure.Values[QuotaKind.Storage] = 85;
        await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(1, 1), Cancellation);
        await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(1, 1), Cancellation);
        var once = await WarningsAsync(platform, workspace);
        measure.Values[QuotaKind.Storage] = 10;
        await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(1, 1), Cancellation);
        measure.Values[QuotaKind.Storage] = 90;
        await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(1, 1), Cancellation);

        once.Should().Be(1);
        (await WarningsAsync(platform, workspace)).Should().Be(2, "falling below the soft limit and reaching it again warns again");
    }

    [Fact]
    public async Task Hard_stop__rejects_new_work_with_quota_exceeded()
    {
        var (platform, measure) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 1000), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.Storage, new SetQuotaRequest(null, 100), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.ConcurrentRuns, new SetQuotaRequest(null, 2), Cancellation);
        measure.Values[QuotaKind.Storage] = 60;
        measure.Values[QuotaKind.ConcurrentRuns] = 2;

        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 999, Cancellation);
        var underTokens = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 1, Cancellation);
        var atTokens = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);
        var smallUpload = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(40, 1), Cancellation);
        var largeUpload = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(41, 1), Cancellation);
        var run = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.RunStart, null, Cancellation);
        var ingestion = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.IngestionStart, null, Cancellation);
        var elsewhere = await Quotas(platform).AdmitAsync(WorkspaceId.New(), QuotaAdmissionPoint.CompletionStart, null, Cancellation);

        underTokens.IsSuccess.Should().BeTrue();
        atTokens.Error.Code.Should().Be(QuotaErrorCodes.Exceeded);
        atTokens.Error.Kind.Should().Be(ErrorKind.RateLimited);
        atTokens.Error.Metadata!["quota"].Should().Be("tokensPerMonth");
        smallUpload.IsSuccess.Should().BeTrue("60 bytes and 40 more fill the 100 exactly");
        largeUpload.Error.Code.Should().Be(QuotaErrorCodes.Exceeded);
        run.Error.Code.Should().Be(QuotaErrorCodes.Exceeded, "two runs are going, as many as the workspace may have");
        ingestion.IsSuccess.Should().BeTrue("no limit of pages is set");
        elsewhere.IsSuccess.Should().BeTrue("another workspace has no limit");
        (await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth)).State.Should().Be("exceeded");
    }

    [Fact]
    public async Task Limits__the_platforms_defaults_apply_until_a_workspace_has_its_own__and_invalid_ones_are_refused()
    {
        var (platform, _) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await platform.Settings.SetAsync(QuotaSettings.TokensPerMonth, 50, null, Cancellation);
        await platform.Settings.SetAsync(QuotaSettings.SoftWarningPercent, 50, null, Cancellation);
        await Quotas(platform).RecordAsync(workspace, QuotaKind.TokensPerMonth, 50, Cancellation);

        var byDefault = await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth);
        var refusedByDefault = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 500), Cancellation);
        var own = await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth);
        var admitted = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.CompletionStart, null, Cancellation);
        var invalid = await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(600, 500), Cancellation);
        var negative = await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, -1), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, null), Cancellation);
        var cleared = await QuotaAsync(platform, workspace, QuotaKind.TokensPerMonth);

        byDefault.Should().BeEquivalentTo(new { HardLimit = 50L, SoftLimit = 25L, Overridden = false, State = "exceeded" });
        refusedByDefault.Error.Code.Should().Be(QuotaErrorCodes.Exceeded);
        own.Should().BeEquivalentTo(new { HardLimit = 500L, SoftLimit = 250L, Overridden = true, State = "ok" });
        admitted.IsSuccess.Should().BeTrue();
        invalid.Error.Code.Should().Be(QuotaErrorCodes.Invalid);
        negative.Error.Code.Should().Be(QuotaErrorCodes.Invalid);
        cleared.Should().BeEquivalentTo(new { HardLimit = 50L, Overridden = false });
    }

    [Fact]
    public async Task Deleted_workspace__counts_nothing__and_the_sweep_removes_its_counters_and_limits_left()
    {
        var directory = new WorkspaceList();
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services => services.AddSingleton<IWorkspaceDirectory>(directory));
        var live = directory.Add(WorkspaceId.New());
        var deleted = directory.Add(WorkspaceId.New());
        await Quotas(platform).RecordAsync(live, QuotaKind.TokensPerMonth, 10, Cancellation);
        await Quotas(platform).RecordAsync(deleted, QuotaKind.TokensPerMonth, 10, Cancellation);
        await Quotas(platform).SetAsync(deleted, QuotaKind.TokensPerMonth, new SetQuotaRequest(null, 100), Cancellation);

        // Deleted: what it counted before stays until the sweep, and what arrives after counts nothing.
        directory.Remove(deleted);
        await Quotas(platform).RecordAsync(deleted, QuotaKind.PagesPerMonth, 3, Cancellation);
        var lateCounters = await platform.CountAsync($"SELECT count(*) FROM quota_usage WHERE workspace_id = '{deleted.Value}' AND kind = 'PagesPerMonth'");

        // A workspace made while the sweep runs, so not in the list it read: its counter is newer than the pass.
        platform.Time.Advance(TimeSpan.FromHours(1));
        var made = directory.Add(WorkspaceId.New());
        await Quotas(platform).RecordAsync(made, QuotaKind.TokensPerMonth, 5, Cancellation);
        directory.Remove(made);
        var removed = await platform.Services.GetRequiredService<QuotaSweep>().SweepAsync(Cancellation);

        lateCounters.Should().Be(0, "a deleted workspace counts nothing more");
        removed.Should().Be(2, "the deleted workspace's counter and limit go");
        (await platform.CountAsync($"SELECT count(*) FROM quota_usage WHERE workspace_id = '{deleted.Value}'")).Should().Be(0);
        (await platform.CountAsync($"SELECT count(*) FROM quotas WHERE workspace_id = '{deleted.Value}'")).Should().Be(0);
        (await platform.CountAsync($"SELECT count(*) FROM quota_usage WHERE workspace_id = '{live.Value}'")).Should().Be(1, "a live workspace keeps its counters");
        (await platform.CountAsync($"SELECT count(*) FROM quota_usage WHERE workspace_id = '{made.Value}'")).Should().Be(1, "a counter written after the sweep read the workspaces stays");
    }

    /// <summary>A directory of workspaces the test makes and deletes.</summary>
    private sealed class WorkspaceList : IWorkspaceDirectory
    {
        private readonly HashSet<WorkspaceId> _live = [];

        public WorkspaceId Add(WorkspaceId workspace)
        {
            _live.Add(workspace);
            return workspace;
        }

        public void Remove(WorkspaceId workspace) => _live.Remove(workspace);

        public Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WorkspaceId>>([.. _live]);

        public Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken) => Task.FromResult(_live.Contains(workspace));
    }

    /// <summary>A measure of state quotas whose values the test sets.</summary>
    private sealed class StateMeasure : IQuotaMeasure
    {
        public Dictionary<QuotaKind, long> Values { get; } = [];

        public IReadOnlyCollection<QuotaKind> Kinds { get; } = [QuotaKind.Storage, QuotaKind.Documents, QuotaKind.ConcurrentRuns];

        public Task<long> MeasureAsync(WorkspaceId workspace, QuotaKind kind, CancellationToken cancellationToken) =>
            Task.FromResult(Values.GetValueOrDefault(kind));
    }
}

using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Platform.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Platform.Tests;

/// <summary>
/// The tenant limits (FR-ADM-007; C3.5) on PostgreSQL with a fake clock: each measured as a state, a soft limit that warns
/// once until it falls back, and a hard limit that refuses new work with <c>quota.exceeded</c>.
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
        await Quotas(platform).SetAsync(workspace, QuotaKind.Storage, new SetQuotaRequest(null, 100), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.ConcurrentIngestion, new SetQuotaRequest(null, 2), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.Datasets, new SetQuotaRequest(null, 3), Cancellation);
        measure.Values[QuotaKind.Storage] = 60;
        measure.Values[QuotaKind.ConcurrentIngestion] = 2;
        measure.Values[QuotaKind.Datasets] = 2;

        var smallUpload = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(40, 1), Cancellation);
        var largeUpload = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(41, 1), Cancellation);
        var ingestion = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.IngestionStart, null, Cancellation);
        var dataset = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.DatasetCreate, null, Cancellation);
        var memory = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.MemoryCreate, null, Cancellation);
        var elsewhere = await Quotas(platform).AdmitAsync(WorkspaceId.New(), QuotaAdmissionPoint.IngestionStart, null, Cancellation);

        smallUpload.IsSuccess.Should().BeTrue("60 bytes and 40 more fill the 100 exactly");
        largeUpload.Error.Code.Should().Be(QuotaErrorCodes.Exceeded);
        ingestion.Error.Code.Should().Be(QuotaErrorCodes.Exceeded, "two runs are going, as many as the tenant may have");
        ingestion.Error.Kind.Should().Be(ErrorKind.RateLimited);
        ingestion.Error.Metadata!["quota"].Should().Be("concurrentIngestion");
        dataset.IsSuccess.Should().BeTrue("two datasets of three");
        memory.IsSuccess.Should().BeTrue("no limit of memories is set");
        elsewhere.IsSuccess.Should().BeTrue("another tenant has no limit");
        (await QuotaAsync(platform, workspace, QuotaKind.ConcurrentIngestion)).State.Should().Be("exceeded");
    }

    [Fact]
    public async Task Limits__the_platforms_defaults_apply_until_a_tenant_has_its_own__and_invalid_ones_are_refused()
    {
        var (platform, measure) = await StartAsync(server);
        await using var _ = platform;
        var workspace = WorkspaceId.New();
        await platform.Settings.SetAsync(QuotaSettings.Chunks, 50, null, Cancellation);
        await platform.Settings.SetAsync(QuotaSettings.SoftWarningPercent, 50, null, Cancellation);
        measure.Values[QuotaKind.Chunks] = 50;

        var byDefault = await QuotaAsync(platform, workspace, QuotaKind.Chunks);
        var refusedByDefault = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.IngestionStart, null, Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(null, 500), Cancellation);
        var own = await QuotaAsync(platform, workspace, QuotaKind.Chunks);
        var admitted = await Quotas(platform).AdmitAsync(workspace, QuotaAdmissionPoint.IngestionStart, null, Cancellation);
        var invalid = await Quotas(platform).SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(600, 500), Cancellation);
        var negative = await Quotas(platform).SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(null, -1), Cancellation);
        await Quotas(platform).SetAsync(workspace, QuotaKind.Chunks, new SetQuotaRequest(null, null), Cancellation);
        var cleared = await QuotaAsync(platform, workspace, QuotaKind.Chunks);

        byDefault.Should().BeEquivalentTo(new { HardLimit = 50L, SoftLimit = 25L, Overridden = false, State = "exceeded" });
        refusedByDefault.Error.Code.Should().Be(QuotaErrorCodes.Exceeded);
        own.Should().BeEquivalentTo(new { HardLimit = 500L, SoftLimit = 250L, Overridden = true, State = "ok" });
        admitted.IsSuccess.Should().BeTrue();
        invalid.Error.Code.Should().Be(QuotaErrorCodes.Invalid);
        negative.Error.Code.Should().Be(QuotaErrorCodes.Invalid);
        cleared.Should().BeEquivalentTo(new { HardLimit = 50L, Overridden = false });
    }

    /// <summary>A measure of state quotas whose values the test sets.</summary>
    private sealed class StateMeasure : IQuotaMeasure
    {
        public Dictionary<QuotaKind, long> Values { get; } = [];

        public IReadOnlyCollection<QuotaKind> Kinds { get; } = [.. QuotaKinds.All];

        public Task<long> MeasureAsync(WorkspaceId workspace, QuotaKind kind, CancellationToken cancellationToken) =>
            Task.FromResult(Values.GetValueOrDefault(kind));
    }
}

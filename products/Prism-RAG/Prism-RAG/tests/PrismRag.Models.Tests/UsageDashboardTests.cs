using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Models.Contracts;
using PrismRag.Models.Infrastructure;
using PrismRag.Models.Usage;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Models.Tests.ModelsHost;

namespace PrismRag.Models.Tests;

/// <summary>
/// The usage dashboard (FR-ADM-006): the model calls, the documents uploaded and the pages parsed, which reach the usage
/// sink as records of their own kinds, are reported by day apart from one another, in totals that reconcile with what
/// was recorded and with the quota counters the sink adds to; the CSV export carries the same columns.
/// </summary>
[Trait("Category", "Component")]
[Collection(ModelsDatabaseCollection.Name)]
public sealed class UsageDashboardTests(ModelsHost fixture) : IClassFixture<ModelsHost>
{
    private static readonly DateOnly _today = DateOnly.FromDateTime(TimeProvider.System.GetUtcNow().UtcDateTime);

    private static UsageRecord Upload(WorkspaceId workspace, long bytes, DateTimeOffset at, UserId? user = null) => new()
    {
        Workspace = workspace,
        Kind = UsageKind.DocumentUpload,
        Provider = "knowledge",
        Source = "knowledge.upload",
        OccurredAt = at,
        User = user,
        Units = bytes,
    };

    private static UsageRecord Pages(WorkspaceId workspace, int pages, DateTimeOffset at) => new()
    {
        Workspace = workspace,
        Kind = UsageKind.DocumentPages,
        Provider = "ingestion",
        Source = "ingestion.parse",
        OccurredAt = at,
        Units = pages,
    };

    [Fact]
    public async Task Totals__reconcile_with_the_recorded_model_calls_and_the_ingestion_counters()
    {
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var counters = new CountingQuotas();
        var sink = new DatabaseUsageSink(fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(), counters);
        var now = TimeProvider.System.GetUtcNow();
        var user = UserId.New(IdFactory.System);
        UsageRecord[] calls =
        [
            UsageKit.Record(workspace, "chat", now, input: 100, output: 20, user: user),
            UsageKit.Record(workspace, "chat", now, input: 50, output: 10, outcome: UsageOutcome.Failed),
            UsageKit.Record(workspace, "ingestion.embed", now.AddDays(-1), input: 300, output: 0, model: "scripted-embed"),
        ];
        UsageRecord[] documents = [Upload(workspace, 1_000, now, user), Upload(workspace, 2_500, now.AddDays(-1)), Pages(workspace, 12, now), Pages(workspace, 3, now.AddDays(-1))];

        await sink.WriteAsync([.. calls, .. documents], UsageKit.Cancellation);
        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());
        var report = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage");
        var today = report.Lines.Where(line => line.Day == _today).ToList();

        report.Totals.Should().BeEquivalentTo(new UsageTotals(
            Calls: calls.Length,
            Failures: 1,
            InputTokens: calls.Sum(record => record.InputTokens),
            OutputTokens: calls.Sum(record => record.OutputTokens),
            CachedTokens: 0,
            ReasoningTokens: 0,
            DurationMilliseconds: calls.Sum(record => (long)record.Duration.TotalMilliseconds),
            Documents: 2,
            Pages: 15,
            StorageBytes: 3_500));
        today.Sum(line => line.Documents).Should().Be(1);
        today.Sum(line => line.Pages).Should().Be(12);
        today.Single(line => line.Feature == "knowledge.upload").Should().BeEquivalentTo(new { Calls = 0L, Documents = 1L, StorageBytes = 1_000L, UserId = (Guid?)user.Value });
        counters.Counted[(workspace, QuotaKind.TokensPerMonth)].Should().Be(calls.Sum(record => record.InputTokens + record.OutputTokens), "the quota counts the tokens the report shows");
        counters.Counted[(workspace, QuotaKind.PagesPerMonth)].Should().Be(report.Totals.Pages);
    }

    [Fact]
    public async Task Days_before_the_kept_events__report_documents_pages_and_storage_from_the_roll_up()
    {
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var longAgo = _today.AddYears(-2);
        var now = TimeProvider.System.GetUtcNow();
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(workspace))
        {
            var context = scope.ServiceProvider.GetRequiredService<ModelsDbContext>();
            context.UsageDaily.Add(new UsageDailyRow { WorkspaceId = workspace, Day = longAgo, Kind = UsageKinds.DocumentUpload, Feature = "knowledge.upload", Provider = "knowledge", Calls = 2, Units = 300, UpdatedAt = now });
            context.UsageDaily.Add(new UsageDailyRow { WorkspaceId = workspace, Day = longAgo, Kind = UsageKinds.DocumentPages, Feature = "ingestion.parse", Provider = "ingestion", Calls = 4, Units = 40, UpdatedAt = now });
            context.UsageDaily.Add(new UsageDailyRow { WorkspaceId = workspace, Day = longAgo, Kind = "chat", Feature = "chat", Provider = "scripted", Instance = "main", Model = "scripted-chat", Calls = 9, InputTokens = 900, UpdatedAt = now });
            await context.SaveChangesAsync(UsageKit.Cancellation);
        }

        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());
        var day = longAgo.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var archived = await SendAsync<UsageReportResponse>(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage?from={day}&to={day}");

        archived.Totals.Should().BeEquivalentTo(new { Calls = 9L, InputTokens = 900L, Documents = 2L, Pages = 40L, StorageBytes = 300L });
    }

    [Fact]
    public async Task The_roll_up__keeps_the_units__and_the_export_has_the_documents_pages_and_storage()
    {
        var workspace = await UsageKit.WorkspaceAsync(fixture);
        var now = TimeProvider.System.GetUtcNow();
        await UsageKit.Sink(fixture).WriteAsync([Upload(workspace, 4_096, now), Pages(workspace, 7, now)], UsageKit.Cancellation);
        await new UsageRollup(
            fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(),
            fixture.Host.App.Services.GetRequiredService<SystemScope>(),
            TimeProvider.System).RunAsync(UsageKit.Cancellation);
        var daily = await UsageKit.ReadAsync(fixture, workspace, context => context.UsageDaily.Where(row => row.Day == _today).OrderBy(row => row.Kind));
        using var reader = await fixture.SignedInAsync(ModelsHost.Email, workspace.ToString());

        using var response = await SendRawAsync(reader, HttpMethod.Get, $"api/v1/workspaces/{workspace}/usage/export");
        var lines = (await response.Content.ReadAsStringAsync(UsageKit.Cancellation)).TrimEnd('\n').Split('\n');

        daily.Select(row => (row.Kind, row.Units)).Should().Equal((UsageKinds.DocumentPages, 7d), (UsageKinds.DocumentUpload, 4_096d));
        lines[0].Should().EndWith(",documents,pages,storage_bytes");
        lines.Should().Contain(line => line.Contains(",knowledge.upload,", StringComparison.Ordinal) && line.EndsWith(",1,0,4096", StringComparison.Ordinal));
        lines.Should().Contain(line => line.Contains(",ingestion.parse,", StringComparison.Ordinal) && line.EndsWith(",0,7,0", StringComparison.Ordinal));
    }

    /// <summary>A quota service that only counts what the sink records.</summary>
    private sealed class CountingQuotas : IQuotaService
    {
        public ConcurrentDictionary<(WorkspaceId, QuotaKind), long> Counted { get; } = new();

        public Task<Result> AdmitAsync(WorkspaceId workspace, QuotaAdmissionPoint point, QuotaDemand? demand, CancellationToken cancellationToken) => Task.FromResult(Result.Success());

        public Task RecordAsync(WorkspaceId workspace, QuotaKind kind, long amount, CancellationToken cancellationToken)
        {
            Counted.AddOrUpdate((workspace, kind), amount, (_, before) => before + amount);
            return Task.CompletedTask;
        }

        public Task<WorkspaceQuotasResponse> GetAsync(WorkspaceId workspace, CancellationToken cancellationToken) => Task.FromResult(new WorkspaceQuotasResponse(workspace, []));
    }
}

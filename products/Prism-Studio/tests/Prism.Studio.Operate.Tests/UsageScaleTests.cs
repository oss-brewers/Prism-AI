using System.Diagnostics;
using Microsoft.Extensions.AI;
using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Usage;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;
using static Prism.Studio.Operate.Tests.UsageRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.3: a month of a million ledger rows is grouped by app within two seconds. The ledger's sum by run is Prism Gateway's (its own
/// tests time its SQL); what is timed here is Studio's part: the runs' links read a page at a time and the sums folded into apps. The store's
/// page of links on run_links is checked with PostgreSQL in Apps.Tests' UsageRunsTests.</summary>
public sealed class UsageScaleTests
{
    // A month of a million calls: five a run over 200,000 runs, of which nine in ten have a link, across 40 apps; one model in ten has no price.
    private const int Runs = 200_000;

    private static readonly Guid[] Apps = [.. Enumerable.Range(0, 40).Select(_ => Guid.CreateVersion7())];

    [Fact]
    public async Task A_month_of_a_million_ledger_rows_is_grouped_by_app_within_two_seconds()
    {
        var rig = new UsageRig();
        var sums = new List<UsageSumRow>(Runs);
        for (var i = 0; i < Runs; i++)
        {
            var run = $"run_{i:D7}";
            var priced = i % 10 != 0;
            sums.Add(new UsageSumRow
            {
                Group = new Dictionary<string, string> { ["Run"] = run },
                Calls = 5,
                InputTokens = 5_000,
                OutputTokens = 1_000,
                Cost = priced ? 0.012m : null,
                PricedCost = priced ? 0.012m : null,
                UnpricedCalls = priced ? 0 : 5,
                Currency = "GBP",
            });
            if (i % 10 != 9)
            {
                var n = i / 10 % 40;
                rig.Runs.Add(new UsageRunFacts(run) { App = Apps[n], AppSlug = $"app-{n}", AppName = $"App {n}", Design = Apps[n], DesignSlug = $"design-{n}", Version = 1 + (i % 3), Mode = i % 7 == 0 ? RunMode.Test : RunMode.Live });
            }
        }

        var ledger = new Ledger(sums);
        var service = new UsageService([ledger], new WorkspaceContext(), [rig.Runs], [], rig.Time);
        using var scope = WorkspaceContext.Begin(Member(WorkspaceRole.Admin), WorkspaceRole.Admin);

        // Once to warm up, then timed.
        await service.SumsAsync(new UsageQuery { By = "app" }, Ct);
        var clock = Stopwatch.StartNew();
        var byApp = (await service.SumsAsync(new UsageQuery { By = "app" }, Ct)).Value;
        clock.Stop();

        clock.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
        byApp.Rows.Should().HaveCount(41, "40 apps and the runs without a link under other");
        byApp.Total.Calls.Should().Be(1_000_000);
        byApp.Rows.Sum(r => r.Calls).Should().Be(1_000_000);
        byApp.Rows.Single(r => r.Key == UsageFolding.Other).Calls.Should().Be(100_000);
        byApp.Total.Cost.Should().BeNull();
        byApp.Total.UnpricedCalls.Should().Be(100_000);
        rig.Runs.Largest.Should().Be(IUsageRuns.PageSize, "the links are read a page of runs at a time");
        ledger.GroupedBy.Should().Equal("Run");
    }

    // The ledger's sums by run, as Prism Gateway answers them; the rest of the plane is not used here.
    private sealed class Ledger(IReadOnlyList<UsageSumRow> sums) : IModelPlane
    {
        public IReadOnlyList<string> GroupedBy { get; private set; } = [];

        public string Component => "prism-gateway";

        public bool IsAvailable => true;

        public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => ValueTask.FromResult(new PlaneHealth(true, "test", true));

        public ValueTask<IReadOnlyList<UsageSumRow>> SumUsageAsync(Principal by, UsageSumRequest request, CancellationToken ct)
        {
            GroupedBy = request.GroupBy;
            return ValueTask.FromResult(sums);
        }

        public ValueTask<ModelQuotas> GetQuotasAsync(Principal by, CancellationToken ct) => ValueTask.FromResult(new ModelQuotas());

        public ValueTask<Versioned<ModelSettings>?> GetSettingsAsync(Principal by, CancellationToken ct) => ValueTask.FromResult<Versioned<ModelSettings>?>(null);

        public ValueTask<Versioned<ModelSettings>> UpdateSettingsAsync(Principal by, ModelSettings settings, int expectedVersion, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ConnectionCheckResult> CheckConnectionAsync(Principal by, string connection, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask UpdateQuotasAsync(Principal by, ModelQuotas quotas, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<ModelInfo>> ListModelsAsync(Principal by, string connection, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ModelInfo?> DescribeAsync(Principal by, string modelRef, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<RouteInfo?> ResolveAsync(Principal by, string target, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<decimal?> EstimateCostAsync(Principal by, string modelRef, long inputTokens, long outputTokens, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<UsagePageResult> QueryUsageAsync(Principal by, UsageQueryRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<IChatClient> GetChatClientAsync(Principal by, string target, string feature, ModelTags tags, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<ErasureReport> DeleteTenantAsync(Principal by, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask ExportTenantAsync(Principal by, Stream destination, CancellationToken ct) => throw new NotSupportedException();
    }
}

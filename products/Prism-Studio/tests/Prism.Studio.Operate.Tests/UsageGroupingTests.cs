using System.Globalization;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Usage;
using Prism.Studio.Planes;
using static Prism.Studio.Operate.Tests.UsageRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.3: against a seeded ledger, every grouping's sums equal the ledger's total, by app and by design too, with the runs that have no
/// link counted under "other"; tests are shown apart; a person is named; the series pages stably.</summary>
public sealed class UsageGroupingTests
{
    private static decimal Money(string? value) => value is null ? 0m : decimal.Parse(value, CultureInfo.InvariantCulture);

    [Fact]
    public async Task Every_grouping_adds_up_to_the_ledgers_total()
    {
        var rig = new UsageRig().Seed();
        var ledger = await rig.LedgerTotalAsync();
        ledger.Calls.Should().Be(15, "the seeded calls of acme");

        foreach (var by in UsageDimensions.OfWorkspace)
        {
            var sums = (await rig.SumsAsync(by)).Value;
            sums.Total.Calls.Should().Be(ledger.Calls, by);
            sums.Total.InputTokens.Should().Be(ledger.InputTokens, by);
            sums.Total.OutputTokens.Should().Be(ledger.OutputTokens, by);
            sums.Total.UnpricedCalls.Should().Be(ledger.UnpricedCalls, by);
            Money(sums.Total.PricedCost).Should().Be(ledger.PricedCost!.Value, by);

            sums.Rows.Sum(r => r.Calls).Should().Be(ledger.Calls, $"each call is in one group by {by}");
            sums.Rows.Sum(r => r.InputTokens + r.OutputTokens).Should().Be(ledger.InputTokens + ledger.OutputTokens, by);
            sums.Rows.Sum(r => Money(r.PricedCost)).Should().Be(ledger.PricedCost!.Value, by);
            sums.Rows.Select(r => r.Key).Should().OnlyHaveUniqueItems(by);
        }

        // Two dimensions at once add up as well.
        var pairs = (await rig.SumsAsync("app,model")).Value;
        pairs.Rows.Sum(r => r.Calls).Should().Be(ledger.Calls);
        pairs.Rows.Should().OnlyContain(r => r.Group != null && r.Group.ContainsKey("app") && r.Group.ContainsKey("model"));
    }

    [Fact]
    public async Task By_app_and_by_design_join_the_links_and_count_runs_without_one_under_other()
    {
        var rig = new UsageRig().Seed();

        var apps = (await rig.SumsAsync("app")).Value.Rows.ToDictionary(r => r.Key);
        apps.Keys.Should().BeEquivalentTo(["support-chat", "intake-api", UsageFolding.None, UsageFolding.Other]);
        apps["support-chat"].Calls.Should().Be(5);
        apps["support-chat"].Label.Should().Be("Support chat");
        apps["intake-api"].Calls.Should().Be(2);
        apps[UsageFolding.None].Calls.Should().Be(2, "a test in the editor has a link and no app");
        apps[UsageFolding.Other].Calls.Should().Be(6, "a run Studio has no link for and the calls without a run");

        var designs = (await rig.SumsAsync("design")).Value.Rows.ToDictionary(r => r.Key);
        designs.Keys.Should().BeEquivalentTo(["triage@1", "triage@2", "triage@draft", "intake@3", UsageFolding.Other]);
        designs["triage@1"].Calls.Should().Be(2);
        designs["triage@2"].Calls.Should().Be(3, "a version's evaluation is counted with it");
        designs["triage@2"].Label.Should().Be("Triage v2");
        designs["triage@draft"].Label.Should().Be("Triage (draft)");
        designs[UsageFolding.Other].Calls.Should().Be(6);

        rig.Runs.Calls.Should().Be(2, "the runs of each reading fit in one page of links");
        rig.Models.SumRequests.Should().Be(2, "each reading is one sum of the ledger by run, never a copy of it");
    }

    [Fact]
    public async Task Tests_are_shown_apart_and_can_be_left_out_or_read_alone()
    {
        var rig = new UsageRig().Seed();

        var all = (await rig.SumsAsync("app")).Value;
        all.Mode.Should().Be("all");
        all.Total.Tests!.Calls.Should().Be(3, "a test and an evaluation");
        var apps = all.Rows.ToDictionary(r => r.Key);
        apps["support-chat"].Tests!.Calls.Should().Be(1);
        apps[UsageFolding.None].Tests!.Calls.Should().Be(2);
        apps[UsageFolding.Other].Tests!.Calls.Should().Be(0, "a run without a link is not taken for a test");

        var live = (await rig.SumsAsync("model", mode: "live")).Value.Total;
        var tests = (await rig.SumsAsync("model", mode: "test")).Value.Total;
        live.Calls.Should().Be(12);
        tests.Calls.Should().Be(3);
        (live.InputTokens + tests.InputTokens).Should().Be(all.Total.InputTokens);
        (Money(live.PricedCost) + Money(tests.PricedCost)).Should().Be(Money(all.Total.PricedCost));
    }

    [Fact]
    public async Task A_person_is_named_from_the_directory_and_the_series_pages_stably()
    {
        var rig = new UsageRig().Seed();

        var people = (await rig.SumsAsync("person")).Value.Rows.ToDictionary(r => r.Key);
        people["user:" + Ana.ToString("D")].Label.Should().Be("Ana Silva");
        people["user:bob"].Label.Should().Be("user:bob", "a tag that names no one in the directory is shown as it is");
        people[UsageFolding.None].Calls.Should().Be(2, "calls without a user tag");

        var series = (await rig.SeriesAsync()).Value;
        series.Items.Select(i => i.Day).Should().Equal("2026-12-25", "2026-12-26", "2026-12-27", "2026-12-28");
        series.Items.Should().OnlyContain(i => i.Key == i.Day && i.Currency == "GBP");
        series.NextCursor.Should().BeNull();

        var paged = new List<UsageSumView>();
        string? cursor = null;
        do
        {
            var page = (await rig.SeriesAsync(by: "day,model", cursor: cursor, limit: 2)).Value;
            page.Items.Count.Should().BeLessThanOrEqualTo(2);
            paged.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        paged.Should().BeEquivalentTo((await rig.SeriesAsync(by: "day,model", limit: 1000)).Value.Items, o => o.WithStrictOrdering());
        paged.Sum(p => p.Calls).Should().Be(15);
    }

    [Fact]
    public async Task A_bad_dimension_mode_or_period_is_refused()
    {
        var rig = new UsageRig().Seed();

        foreach (var query in new UsageQuery[]
                 {
                     new() { By = "colour" },
                     new() { By = "app,app" },
                     new() { By = "day,model,app,user" },
                     new() { By = "workspace" },
                     new() { Mode = "sometimes" },
                     new() { From = "yesterday" },
                     new() { From = "2026-12-28", To = "2026-12-01" },
                     new() { From = "2024-01-01", To = "2026-12-01" },
                 })
        {
            var refused = await rig.AsAsync(WorkspaceRole.Admin, s => s.SumsAsync(query, Ct));
            refused.IsFailure.Should().BeTrue(query.ToString());
            refused.Error!.Code.Should().Be("studio.validation", query.ToString());
        }

        // A date as the end is the whole of that day.
        UsageService.Period("2026-12-01", "2026-12-01", rig.Time.GetUtcNow()).Value.Should()
            .Be((new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void A_quota_is_shown_with_what_was_used_in_its_period_and_what_remains()
    {
        var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
        var assigned = new ModelQuotas
        {
            TokensPerDay = 100_000,
            CostPerMonth = 50m,
            Currency = "GBP",
            Used = [new QuotaUsage("TokensPerDay", new DateOnly(2026, 12, 28), 40_000), new QuotaUsage("CostPerMonth", new DateOnly(2026, 12, 1), 62.5m)],
        };

        var lines = UsageService.Quotas(assigned, new ModelQuotaLimits { TokensPerDay = 60_000 }, now).ToDictionary(l => l.Name);
        lines.Keys.Should().BeEquivalentTo(["TokensPerDay", "CostPerMonth"]);
        var tokens = lines["TokensPerDay"];
        (tokens.Limit, tokens.Used, tokens.Remaining, tokens.Unit, tokens.Operator, tokens.Workspace).Should().Be((60_000m, 40_000m, 20_000m, "tokens", 100_000m, 60_000m));
        (tokens.PeriodStart, tokens.PeriodEnd).Should().Be((new DateOnly(2026, 12, 28), new DateOnly(2026, 12, 29)));
        var cost = lines["CostPerMonth"];
        (cost.Limit, cost.Used, cost.Remaining, cost.Unit).Should().Be((50m, 62.5m, 0m, "GBP"), "a limit used up leaves nothing, never less");
        (cost.PeriodStart, cost.PeriodEnd).Should().Be((new DateOnly(2026, 12, 1), new DateOnly(2027, 1, 1)));
    }
}

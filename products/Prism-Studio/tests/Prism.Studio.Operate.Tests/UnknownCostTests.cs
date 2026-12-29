using Prism.Studio.Operate.Usage;
using Prism.Studio.Planes;
using static Prism.Studio.Operate.Tests.UsageRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.3 (STU-OPS-2): a model without a price gives a null cost in every grouping, and never zero; a total that includes one says so; what
/// had a price is still said apart.</summary>
public sealed class UnknownCostTests
{
    [Fact]
    public async Task A_model_without_a_price_gives_null_in_every_grouping_and_never_zero()
    {
        var rig = new UsageRig().Seed();

        foreach (var by in UsageDimensions.OfWorkspace)
        {
            var sums = (await rig.SumsAsync(by)).Value;
            foreach (var row in sums.Rows.Append(sums.Total))
            {
                if (row.UnpricedCalls > 0)
                {
                    row.Cost.Should().BeNull($"{row.Key} by {by} has calls without a price");
                }
                else
                {
                    row.Cost.Should().NotBeNull($"{row.Key} by {by} had a price for every call").And.Be(row.PricedCost);
                }

                if (row.UnpricedCalls == row.Calls)
                {
                    row.PricedCost.Should().BeNull($"no call of {row.Key} by {by} had a price, which is not zero");
                }
            }

            sums.Total.Cost.Should().BeNull(by);
            sums.Total.UnpricedCalls.Should().Be(3, $"the total says how many calls had no price, by {by}");
        }

        var llama = (await rig.SumsAsync("model")).Value.Rows.Single(r => r.Key == "local/llama-4");
        (llama.Cost, llama.PricedCost, llama.Calls, llama.UnpricedCalls).Should().Be((null, null, 3L, 3L));

        // A group that mixes them keeps what had a price apart: the run of version 2 used both.
        var mixed = (await rig.SumsAsync("design")).Value.Rows.Single(r => r.Key == "triage@2");
        mixed.Cost.Should().BeNull();
        mixed.PricedCost.Should().Be("0.005", "1,000 tokens of acme-ai/fast and the evaluation's 1,500, at 0.002 a thousand");
        mixed.UnpricedCalls.Should().Be(1);

        // A group whose every call had a price has its cost.
        (await rig.SumsAsync("app")).Value.Rows.Single(r => r.Key == "intake-api").Cost.Should().Be("0.008");
    }

    [Fact]
    public async Task The_series_marks_a_day_with_unpriced_calls_and_the_csv_leaves_an_unknown_cost_empty()
    {
        var rig = new UsageRig().Seed();

        var days = (await rig.SeriesAsync()).Value.Items.ToDictionary(d => d.Day!);
        days["2026-12-25"].Cost.Should().Be("0.033", "every call of the 25th had a price");
        days["2026-12-26"].Cost.Should().BeNull();
        days["2026-12-26"].UnpricedCalls.Should().Be(1);

        var sums = (await rig.SumsAsync("model")).Value;
        var csv = UsageService.Csv(sums.Rows, sums.Total, sums.Currency).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        csv[0].Should().Be("key,label,cost,priced_cost,currency,calls,input_tokens,output_tokens,unpriced_calls,test_cost,test_calls");
        csv.Single(l => l.StartsWith("local/llama-4,", StringComparison.Ordinal)).Should().StartWith("local/llama-4,local/llama-4,,,GBP,3,");
        csv[^1].Should().StartWith("total,Total,,").And.Contain(",3,", "the total's unknown cost is empty and its unpriced calls counted");
        csv.Should().NotContain(l => l.Contains(",0,GBP", StringComparison.Ordinal), "no unknown cost is written as zero");
    }

    [Fact]
    public void A_label_a_spreadsheet_would_take_for_a_formula_is_written_as_text()
    {
        var row = new UsageSumView("=cmd", "=HYPERLINK(\"x\")") { Cost = "1", PricedCost = "1", Calls = 1 };
        var line = UsageService.Csv([row], null, "GBP").Split('\n')[1];
        line.Should().StartWith("'=cmd,\"'=HYPERLINK(\"\"x\"\")\",1,1,GBP,1,");
    }

    [Fact]
    public async Task Across_workspaces_a_workspace_that_used_an_unpriced_model_has_no_cost()
    {
        var rig = new UsageRig().Seed();

        var across = (await rig.Service().AcrossAsync(Ana, new UsageQuery(), Ct)).Value.Items.ToDictionary(w => w.Key);
        across["globex"].Cost.Should().BeNull();
        across["globex"].PricedCost.Should().Be("0.1");
        across["globex"].UnpricedCalls.Should().Be(1);
        across["globex"].Tests.Should().BeNull("across workspaces tests cannot be told apart");
    }

    [Fact]
    public void A_tally_of_nothing_costs_zero_and_one_of_unpriced_calls_alone_is_unknown()
    {
        var empty = new UsageTally();
        (empty.Cost, empty.PricedCost).Should().Be((0m, null));

        var unpriced = new UsageTally();
        unpriced.Add(new UsageSumRow { Calls = 2, InputTokens = 10, UnpricedCalls = 2 });
        (unpriced.Cost, unpriced.PricedCost).Should().Be((null, null));

        var mixed = new UsageTally();
        mixed.Add(new UsageSumRow { Calls = 1, Cost = 0.5m, PricedCost = 0.5m });
        mixed.Add(new UsageSumRow { Calls = 2, UnpricedCalls = 1, PricedCost = 0.25m });
        (mixed.Cost, mixed.PricedCost, mixed.UnpricedCalls).Should().Be((null, 0.75m, 1L));
    }
}

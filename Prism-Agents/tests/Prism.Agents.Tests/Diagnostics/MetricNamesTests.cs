using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Diagnostics;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: the instruments of design 11, section 3 (OBS-2, TEN-10, PLT-10): each instrument's name, kind, unit and dimensions are the
/// committed list (<c>Snapshots/telemetry-instruments.txt</c>), which is the list the design publishes; none counts tokens or cost, which are
/// Prism Gateway's; the tenant is a dimension only with <c>MetricsByTenant</c>. Each test listens to its own host's meter alone.</summary>
[Trait("Category", "Component")]
public sealed partial class MetricNamesTests
{
    /// <summary>Instruments of Prism-Agents on meters of their own, which the design's table lists besides.</summary>
    private static readonly string[] OtherMeters =
        ["prism.agents.quota.warnings", "prism.agents.context.strategy_rejected", "prism.agents.store.round_trips", "prism.agents.store.duration"];

    [Fact]
    public async Task Every_instrument_unit_and_dimension_matches_the_committed_list()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], runHost: true);
        using var metrics = MetricCapture.Of(rig.Host);
        var committed = Committed();

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);
        await WaitUntilAsync(() => metrics.Of(Metrics.RunActive).Count >= 2);

        result.Status.Should().Be(RunStatus.Completed);
        var published = Published(metrics.Meter);
        var actual = string.Join('\n', published.Select(i => $"{i.Name} | {Kind(i)} | {i.Unit}")) + '\n';
        var expected = string.Join('\n', committed.Select(c => $"{c.Name} | {c.Kind} | {c.Unit}")) + '\n';
        actual.Should().Be(expected, "the instruments are the committed list, in its order");
        foreach (var measurement in metrics.Measurements)
        {
            measurement.Tags.Select(t => t.Key).Should().BeSubsetOf(committed.Single(c => c.Name == measurement.Instrument.Name).Dimensions, $"the dimensions of {measurement.Instrument.Name} are the committed ones");
        }

        metrics.Sum(Metrics.RunStarted).Should().Be(1);
        metrics.Of(Metrics.RunEnded).Should().ContainSingle().Which.Tags.Should().Contain(
            [new(Attributes.AgentName, "support"), new(Attributes.Status, "completed"), new(Attributes.EndReason, "completed")]);
        metrics.Of(Metrics.ToolCalls).Should().ContainSingle().Which.Tags.Should().Contain(new KeyValuePair<string, object?>(Attributes.ToolOutcome, "succeeded"));
        metrics.Of(Metrics.StepDuration).Should().HaveCount(2);
        metrics.Of(Metrics.StepCommitDuration).Should().HaveCount(2).And.OnlyContain(m => m.Tags.Any(t => t.Key == Attributes.StoreKind));
        metrics.Sum(Metrics.RunActive).Should().Be(0, "every segment that began has rested");
    }

    [Fact]
    public void No_token_or_cost_instrument_is_defined_here()
    {
        using var set = new AgentMetrics(null, null);

        Published(set.Meter).Select(i => i.Name).Should().NotContain(n => n.Contains("token", StringComparison.Ordinal) || n.Contains("cost", StringComparison.Ordinal),
            "token and cost metrics are Prism Gateway's");
        Published(set.Meter).Should().OnlyContain(i => i.Name.StartsWith(MetricPrefix, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tenant_dimension_appears_only_with_the_option(bool byTenant)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.WithOptions(o => o.Telemetry.MetricsByTenant = byTenant), runHost: true);
        using var metrics = MetricCapture.Of(rig.Host);

        await rig.Host.Runner.RunAsync(Request(), Ct);
        await WaitUntilAsync(() => metrics.Of(Metrics.RunEnded).Count == 1);

        metrics.Measurements.Should().NotBeEmpty();
        if (byTenant)
        {
            metrics.Measurements.Should().OnlyContain(m => m.Tags.Any(t => t.Key == Attributes.TenantId && Equals(t.Value, rig.Host.Tenant.Value)));
        }
        else
        {
            metrics.Measurements.Should().NotContain(m => m.Tags.Any(t => t.Key == Attributes.TenantId));
        }
    }

    [Fact]
    public void The_committed_list_is_the_one_the_design_publishes()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "Prism-Agents", "design", "11-observability-hosting-and-operations.md")).ReplaceLineEndings("\n");
        var start = text.IndexOf("## 3. Metrics", StringComparison.Ordinal);
        var end = text.IndexOf("## 4. Logs", start, StringComparison.Ordinal);
        var rows = text[start..end].Split('\n').Where(l => l.StartsWith("| `prism.agents.", StringComparison.Ordinal))
            .Select(l => InstrumentName().Match(l).Groups[1].Value).ToList();

        rows.Should().BeEquivalentTo(Committed().Select(c => c.Name).Concat(OtherMeters), "the design's table lists every instrument of Prism-Agents");
    }

    [Fact]
    public void The_meter_is_the_hosts_own_and_two_hosts_never_share_one()
    {
        var services = new ServiceCollection().AddPrismAgents(o => o.Tenancy.SingleTenant()).Services;
        using var first = services.BuildServiceProvider();
        using var second = services.BuildServiceProvider();

        var a = AgentMetrics.Of(first);
        var b = AgentMetrics.Of(second);

        a.Meter.Should().NotBeSameAs(b.Meter);
        (a.Meter.Name, a.Meter.Version).Should().Be((PrismAgentsTelemetry.Name, PrismAgentsTelemetry.Version));
        AgentMetrics.Of(null).Should().BeSameAs(AgentMetrics.Shared);
        a.ByTenant.Should().BeFalse();
        first.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Telemetry.ResumeMode.Should().Be(TelemetryResumeMode.Continue);
    }

    [Fact]
    public void The_wire_names_of_statuses_and_reasons_are_snake_case()
    {
        (AgentMetrics.Wire(RunStatus.Completed), AgentMetrics.Wire(RunEndReason.TokenBudget), AgentMetrics.Wire(RunEndReason.AgentVersionUnavailable))
            .Should().Be(("completed", "token_budget", "agent_version_unavailable"));
        AgentMetrics.IsBudgetStop(RunEndReason.CostBudget).Should().BeTrue();
        AgentMetrics.IsBudgetStop(RunEndReason.Completed).Should().BeFalse();
    }

    internal static IReadOnlyList<(string Name, string Kind, string? Unit, IReadOnlyList<string> Dimensions)> Committed() =>
        [.. File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Snapshots", "telemetry-instruments.txt"))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.Split('|', StringSplitOptions.TrimEntries))
            .Select(p => (p[0], p[1], p[2].Length == 0 ? null : p[2], (IReadOnlyList<string>)[.. p[3].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]))];

    internal static IReadOnlyList<Instrument> Published(Meter meter)
    {
        var instruments = new List<Instrument>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter, meter))
                {
                    instruments.Add(instrument);
                }
            },
        };
        listener.Start();
        return instruments;
    }

    private static string Kind(Instrument instrument) => instrument.GetType().Name switch
    {
        var n when n.StartsWith("UpDownCounter", StringComparison.Ordinal) => "updowncounter",
        var n when n.StartsWith("Counter", StringComparison.Ordinal) => "counter",
        var n when n.StartsWith("Histogram", StringComparison.Ordinal) => "histogram",
        var n => n.ToLower(CultureInfo.InvariantCulture),
    };

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository's design folder was not found above the test's directory.");
    }

    [GeneratedRegex(@"^\| `([a-z_.]+)`")]
    private static partial Regex InstrumentName();
}

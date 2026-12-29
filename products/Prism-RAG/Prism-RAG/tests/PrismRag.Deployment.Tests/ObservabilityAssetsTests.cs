using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Infrastructure.Telemetry;
using YamlDotNet.RepresentationModel;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// The observability pack of <c>deploy/observability</c> against the code (NFR-OBS-007, WP-9.8): the dashboards and the
/// alert rules read only metrics the hosts emit, as the telemetry catalogue names them in a Prometheus-compatible store;
/// every instrument of the catalogue is on a dashboard; and the dashboards and alerts the plan lists are there.
/// </summary>
public sealed partial class ObservabilityAssetsTests
{
    private static readonly string _root = Path.Combine(Repository.SolutionRoot, "deploy", "observability");

    private static readonly HashSet<string> _known = [.. TelemetryCatalog.Instruments.SelectMany(Series)];

    // The attributes of the instruments, as labels, which an expression names beside the metrics.
    private static readonly HashSet<string> _labels = [.. TelemetryCatalog.Instruments.SelectMany(instrument => instrument.Attributes).Select(attribute => attribute.Replace('.', '_'))];

    // Cut to knowledge (C7.3): the runs of agents and workflows left with them; the ingestion runs are on the ingestion dashboard.
    public static TheoryData<string> Dashboards => [.. new[] { "requests", "queues", "ingestion", "retrieval", "sources", "models" }];

    [Theory]
    [MemberData(nameof(Dashboards))]
    public void A_dashboard__reads_only_metrics_of_the_catalogue(string name)
    {
        var dashboard = JsonElement.Parse(File.ReadAllText(Path.Combine(_root, "grafana", "dashboards", $"{name}.json")));
        dashboard.GetProperty("uid").GetString().Should().Be($"prismrag-{name}");
        var expressions = dashboard.GetProperty("panels").EnumerateArray()
            .SelectMany(panel => panel.GetProperty("targets").EnumerateArray())
            .Select(target => target.GetProperty("expr").GetString()!)
            .ToList();
        expressions.Should().NotBeEmpty();
        expressions.SelectMany(Metrics).Should().OnlyContain(metric => _known.Contains(metric), "a dashboard reads what the hosts emit");
    }

    [Fact]
    public void Every_instrument_of_the_catalogue__is_on_a_dashboard()
    {
        var used = Directory.GetFiles(Path.Combine(_root, "grafana", "dashboards"), "*.json")
            .SelectMany(file => JsonElement.Parse(File.ReadAllText(file)).GetProperty("panels").EnumerateArray())
            .SelectMany(panel => panel.GetProperty("targets").EnumerateArray())
            .SelectMany(target => Metrics(target.GetProperty("expr").GetString()!))
            .ToHashSet(StringComparer.Ordinal);
        TelemetryCatalog.Instruments.Where(instrument => !Series(instrument).Any(used.Contains)).Select(instrument => instrument.Name).Should().BeEmpty();
    }

    [Fact]
    public void The_alert_rules__cover_the_plan_and_read_only_metrics_of_the_catalogue()
    {
        var yaml = new YamlStream();
        using (var reader = new StringReader(File.ReadAllText(Path.Combine(_root, "prometheus", "alerts.yaml"))))
        {
            yaml.Load(reader);
        }

        var rules = ((YamlSequenceNode)((YamlMappingNode)yaml.Documents[0].RootNode)["groups"])
            .Cast<YamlMappingNode>()
            .SelectMany(group => ((YamlSequenceNode)group["rules"]).Cast<YamlMappingNode>())
            .ToList();
        var alerts = rules.ToDictionary(rule => rule["alert"].ToString(), rule => rule["expr"].ToString(), StringComparer.Ordinal);

        // Queue age, error rate, provider breaker open, dead letters, disk and memory (the plan's list).
        alerts.Keys.Should().Contain(["PrismRagQueueAgeHigh", "PrismRagApiErrorRateHigh", "PrismRagDeadLetters", "PrismRagDiskSpaceLow", "PrismRagMemoryHigh", "PrismRagIngestionFailuresHigh", "PrismRagExtractionFailing"]);
        alerts.Values.SelectMany(Metrics).Should().OnlyContain(metric => _known.Contains(metric));
        rules.Should().OnlyContain(rule => ((YamlMappingNode)rule["labels"]).Children.ContainsKey(new YamlScalarNode("severity")) && ((YamlMappingNode)rule["annotations"]).Children.ContainsKey(new YamlScalarNode("summary")));
    }

    [Fact]
    public void The_collector_of_the_observability_profile__offers_the_metrics_for_scraping()
    {
        var text = File.ReadAllText(Path.Combine(Repository.SolutionRoot, "deploy", "compose", "standard", "otel-collector.yaml"));
        text.Should().Contain("prometheus:").And.Contain("0.0.0.0:8889").And.Contain("exporters: [otlp/dashboard, prometheus]");
    }

    // The series a store keeps for an instrument: a histogram's buckets, sum and count.
    private static IEnumerable<string> Series(TelemetryInstrument instrument) =>
        instrument.Kind == InstrumentKind.Histogram
            ? [instrument.PrometheusName + "_bucket", instrument.PrometheusName + "_sum", instrument.PrometheusName + "_count"]
            : [instrument.PrometheusName];

    private static IEnumerable<string> Metrics(string expression) => MetricName().Matches(expression).Select(match => match.Value).Where(name => !_labels.Contains(name));

    [GeneratedRegex(@"\b(?:prism_rag|prism_gateway|gen_ai|http_server)_[a-z0-9_]+\b")]
    private static partial Regex MetricName();
}

using System.Text.Json;
using System.Text.RegularExpressions;
using PrismRag.Infrastructure.Telemetry;
using YamlDotNet.RepresentationModel;

namespace PrismRag.Deployment.Tests;

/// <summary>
/// <c>TelemetryNamesTests</c> (C7.3; L11, section 5): every instrument a dashboard or an alert rule of
/// <c>deploy/observability</c> reads exists. It is in the telemetry catalogue, and the code creates it: each instrument of
/// a Prism-RAG meter is created in <c>src</c> under the catalogue's name, with its kind and, where the code gives one, its
/// unit; and the code creates no Prism-RAG instrument the catalogue leaves out. The instruments of Prism Gateway and of
/// ASP.NET Core are created by those packages and checked by the metrics inventory of the API suite.
/// </summary>
public sealed partial class TelemetryNamesTests
{
    private static readonly string _observability = Path.Combine(Repository.SolutionRoot, "deploy", "observability");

    private static readonly string[] _externalMeters = [TelemetryCatalog.GatewayMeter, TelemetryCatalog.AspNetCoreMeter];

    // The instruments the source creates, by name: the kind of the call and the unit it passes, if any.
    private static readonly Lazy<IReadOnlyList<(string Name, InstrumentKind Kind, string? Unit, string File)>> _created = new(ScanSource);

    [Fact]
    public void Every_metric_a_dashboard_or_an_alert_reads__is_an_instrument_of_the_catalogue_that_the_code_creates()
    {
        var series = TelemetryCatalog.Instruments.SelectMany(instrument => Series(instrument).Select(name => (Series: name, Instrument: instrument)))
            .ToDictionary(entry => entry.Series, entry => entry.Instrument, StringComparer.Ordinal);
        var labels = TelemetryCatalog.Instruments.SelectMany(instrument => instrument.Attributes).Select(attribute => attribute.Replace('.', '_')).ToHashSet(StringComparer.Ordinal);
        var read = DashboardExpressions().Concat(AlertExpressions())
            .SelectMany(entry => MetricName().Matches(entry.Expression).Select(match => (entry.Source, Metric: match.Value)))
            .Where(entry => !labels.Contains(entry.Metric))
            .ToArray();
        var created = _created.Value.Select(instrument => instrument.Name).ToHashSet(StringComparer.Ordinal);

        read.Should().NotBeEmpty();
        read.Where(entry => !series.ContainsKey(entry.Metric)).Select(entry => $"{entry.Source}: {entry.Metric}")
            .Should().BeEmpty("a dashboard or an alert reads only the series of the catalogue's instruments");
        read.Where(entry => series.TryGetValue(entry.Metric, out var instrument) && !_externalMeters.Contains(instrument.Meter) && !created.Contains(instrument.Name))
            .Select(entry => $"{entry.Source}: {entry.Metric}")
            .Should().BeEmpty("every instrument a dashboard or an alert reads is created by the code");
    }

    [Fact]
    public void The_catalogue_of_Prism_RAG_instruments__equals_what_the_code_creates()
    {
        var own = TelemetryCatalog.Instruments.Where(instrument => !_externalMeters.Contains(instrument.Meter)).ToArray();
        var created = _created.Value;

        own.Where(instrument => !created.Any(found => found.Name == instrument.Name)).Select(instrument => instrument.Name)
            .Should().BeEmpty("every instrument of the catalogue is created by the code");
        created.Where(found => !own.Any(instrument => instrument.Name == found.Name)).Select(found => $"{found.File}: {found.Name}")
            .Should().BeEmpty("every Prism-RAG instrument the code creates is in the catalogue (TelemetryCatalog), where dashboards and alerts find it");
        foreach (var instrument in own)
        {
            foreach (var found in created.Where(found => found.Name == instrument.Name))
            {
                found.Kind.Should().Be(instrument.Kind, $"{found.File} creates {found.Name} as the catalogue says");
                if (found.Unit is { } unit)
                {
                    unit.Should().Be(instrument.Unit, $"{found.File} gives {found.Name} the catalogue's unit");
                }
            }
        }
    }

    [Fact]
    public void The_knowledge_instruments__are_on_the_dashboards()
    {
        // Strategy rounds, grades and unsupported sentences (C5.9, C5.2); extraction and the compile stage as the stage
        // durations of ingestion (node types extractor and compiler).
        var expressions = string.Join('\n', DashboardExpressions().Select(entry => entry.Expression));

        expressions.Should().Contain("prism_rag_retrieval_corrections_total")
            .And.Contain("prism_rag_retrieval_grades_total")
            .And.Contain("prism_rag_answers_unsupported_total")
            .And.Contain("node_type=\"extractor\"")
            .And.Contain("node_type=\"compiler\"");
    }

    private static IEnumerable<(string Source, string Expression)> DashboardExpressions() =>
        Directory.GetFiles(Path.Combine(_observability, "grafana", "dashboards"), "*.json").Order(StringComparer.Ordinal)
            .SelectMany(file => JsonElement.Parse(File.ReadAllText(file)).GetProperty("panels").EnumerateArray()
                .SelectMany(panel => panel.GetProperty("targets").EnumerateArray())
                .Select(target => (Path.GetFileName(file), target.GetProperty("expr").GetString()!)));

    private static IEnumerable<(string Source, string Expression)> AlertExpressions()
    {
        var yaml = new YamlStream();
        using (var reader = new StringReader(File.ReadAllText(Path.Combine(_observability, "prometheus", "alerts.yaml"))))
        {
            yaml.Load(reader);
        }

        return ((YamlSequenceNode)((YamlMappingNode)yaml.Documents[0].RootNode)["groups"])
            .Cast<YamlMappingNode>()
            .SelectMany(group => ((YamlSequenceNode)group["rules"]).Cast<YamlMappingNode>())
            .Select(rule => ($"alerts.yaml {rule["alert"]}", rule["expr"].ToString()));
    }

    // The series a store keeps for an instrument: a histogram's buckets, sum and count.
    private static IEnumerable<string> Series(TelemetryInstrument instrument) =>
        instrument.Kind == InstrumentKind.Histogram
            ? [instrument.PrometheusName + "_bucket", instrument.PrometheusName + "_sum", instrument.PrometheusName + "_count"]
            : [instrument.PrometheusName];

    private static List<(string Name, InstrumentKind Kind, string? Unit, string File)> ScanSource()
    {
        var root = Path.Combine(Repository.SolutionRoot, "src");
        var found = new List<(string, InstrumentKind, string?, string)>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Repository.SolutionRoot, path).Replace('\\', '/');
            if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/Generated/", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match match in Creation().Matches(File.ReadAllText(path)))
            {
                var kind = match.Groups["call"].Value switch
                {
                    "Histogram" => InstrumentKind.Histogram,
                    "ObservableGauge" or "Gauge" => InstrumentKind.Gauge,
                    _ => InstrumentKind.Counter,
                };
                found.Add((match.Groups["name"].Value, kind, match.Groups["unit"].Success ? match.Groups["unit"].Value : null, relative));
            }
        }

        return found;
    }

    // A call that creates an instrument of Prism-RAG: CreateCounter<long>("prism.rag.…", "{unit}", …), with or without a
    // type argument, a unit, or a callback between the name and the unit (an observable gauge's).
    [GeneratedRegex(@"\.Create(?<call>Counter|Histogram|UpDownCounter|ObservableGauge|ObservableCounter|Gauge)(?:<[^>]+>)?\(\s*""(?<name>prism\.rag\.[a-z0-9_.]+)""\s*,\s*(?:(?:""(?<unit>[^""]*)"")|(?:\(\)\s*=>[^;]*?,\s*""(?<unit>[^""]*)""))?")]
    private static partial Regex Creation();

    [GeneratedRegex(@"\b(?:prism_rag|prism_gateway|gen_ai|http_server)_[a-z0-9_]+\b")]
    private static partial Regex MetricName();
}

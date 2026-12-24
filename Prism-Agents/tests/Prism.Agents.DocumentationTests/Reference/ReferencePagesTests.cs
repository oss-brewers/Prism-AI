using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Agents.Audit;
using Prism.Agents.Cli;
using Prism.Agents.Diagnostics;
using Prism.Agents.PrismRag;
using Prism.Agents.Security;

namespace Prism.Agents.DocumentationTests.Reference;

/// <summary>The reference pages of <c>docs/</c> that list names the code defines (WP-8.10; NFR-MNT-2: "every option, error code, permission,
/// audit action and instrument is documented"): each is a generated block, computed here from the code and compared with the page, or a
/// hand-written table checked against the code. A name added, renamed or removed fails until the page is updated.</summary>
[Trait("Category", "Unit")]
public sealed partial class ReferencePagesTests
{
    [Fact]
    public void The_telemetry_reference_lists_every_span_attribute_event_and_instrument()
    {
        Docs.AssertGenerated("operations/telemetry.md", "spans", Constants(typeof(PrismAgentsTelemetryNames.Spans), "Span"));
        Docs.AssertGenerated("operations/telemetry.md", "attributes", Constants(typeof(PrismAgentsTelemetryNames.Attributes), "Attribute")
            + Constants(typeof(PrismRagTelemetry), "Attribute", skipHeader: true, only: v => !v.StartsWith(PrismAgentsTelemetryNames.MetricPrefix, StringComparison.Ordinal)));
        Docs.AssertGenerated("operations/telemetry.md", "events", Constants(typeof(PrismAgentsTelemetryNames.Events), "Event"));
        Docs.AssertGenerated("operations/telemetry.md", "metrics", Instruments());
    }

    [Fact]
    public void Every_metric_name_of_the_names_class_is_an_instrument_of_the_code()
    {
        var instruments = InstrumentList().Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var name in Values(typeof(PrismAgentsTelemetryNames.Metrics)))
        {
            instruments.Should().Contain(name, "a metric name the names class declares is created by an instrument");
        }
    }

    [Fact]
    public void The_permissions_reference_lists_every_permission()
    {
        Docs.AssertGenerated("reference/permissions.md", "permissions", Constants(typeof(Permissions), "Permission"));
    }

    [Fact]
    public void The_permissions_reference_shows_the_authorization_matrix_as_its_record_states_it()
    {
        // The record of WP-3.6 is the table AuthorizationMatrixTests checks against the services; the page shows the same rows.
        var record = File.ReadAllText(Path.Combine(Docs.RepositoryRoot, "design", "Prism-Agents", "implementation", "records", "wp-3.6-authorization-matrix.md")).ReplaceLineEndings("\n");
        static IEnumerable<string> Operations(string text) => Docs.TableRows(text).Where(r => r.Length == 4 && r[0].StartsWith("`I", StringComparison.Ordinal))
            .Select(r => string.Join(" | ", r.Select(Docs.Unquote)));
        var expected = Operations(record).ToList();
        expected.Should().HaveCountGreaterThan(30, "the record lists the operations of the four services");
        Operations(Docs.Read("reference/permissions.md")).Should().BeEquivalentTo(expected, o => o.WithStrictOrdering(), "the page's matrix is the record's");
    }

    [Fact]
    public void The_audit_reference_lists_every_action_outcome_and_kind_of_actor()
    {
        Docs.AssertGenerated("reference/audit-actions.md", "actions", Constants(typeof(AuditActions), "Action", order: AuditActions.All));
        Docs.AssertGenerated("reference/audit-actions.md", "outcomes", Constants(typeof(AuditOutcomes), "Outcome"));
        Docs.AssertGenerated("reference/audit-actions.md", "actors", Constants(typeof(AuditActorKinds), "Kind of actor"));
    }

    [Fact]
    public async Task The_command_line_reference_shows_the_help_of_every_command()
    {
        var overview = await Help("--help");
        var commands = HelpCommand().Matches(overview.Split("Commands:")[1].Split("\n\n")[0]).Select(m => m.Groups["words"].Value.Trim()).ToList();
        commands.Should().Contain(["migrate", "config explain", "audit verify"], "the overview lists the commands");
        var text = new StringBuilder();
        text.Append("```text\n").Append(overview.TrimEnd()).Append("\n```\n");
        foreach (var command in commands)
        {
            text.Append("\n### `prism-agents ").Append(command).Append("`\n\n```text\n");
            text.Append((await Help([.. command.Split(' '), "--help"])).TrimEnd()).Append("\n```\n");
        }

        Docs.AssertGenerated("operations/cli.md", "commands", text.ToString());
    }

    [Fact]
    public void The_http_reference_lists_every_route_of_the_server_package()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(Docs.AgentsRoot, "docs", "reference", "server-openapi.json")));
        var prefix = "/agents-api";
        var routes = new List<(string Tag, string Method, string Path, string Summary)>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var tag = operation.Value.TryGetProperty("tags", out var tags) && tags.GetArrayLength() > 0 ? tags[0].GetString()! : "Other";
                var summary = operation.Value.TryGetProperty("summary", out var s) ? s.GetString() : null;
                routes.Add((tag, operation.Name.ToUpperInvariant(), path.Name.StartsWith(prefix, StringComparison.Ordinal) ? path.Name[prefix.Length..] : path.Name, summary ?? string.Empty));
            }
        }

        routes.Should().NotBeEmpty();
        var text = new StringBuilder();
        foreach (var group in routes.GroupBy(r => r.Tag))
        {
            text.Append("### ").Append(group.Key).Append("\n\n| Route | What it does |\n|---|---|\n");
            foreach (var route in group)
            {
                text.Append(CultureInfo.InvariantCulture, $"| `{route.Method} {route.Path}` | {Docs.Cell(route.Summary)} |\n");
            }

            text.Append('\n');
        }

        Docs.AssertGenerated("operations/http-api.md", "routes", text.ToString());
    }

    [Fact]
    public void The_troubleshooting_page_has_a_row_for_every_error_code_with_its_kind_and_whether_a_retry_can_succeed()
    {
        // The page is written by hand, for what to do about each code; the code, its kind and its retry flag are checked against the catalogue.
        var rows = Docs.TableRows(Docs.Read("reference/error-codes.md")).Where(r => r.Length >= 4 && r[0].StartsWith('`')).ToList();
        var documented = rows.Select(r => Docs.Unquote(r[0])).ToList();
        documented.Should().OnlyHaveUniqueItems("each code has one row");
        documented.Should().BeEquivalentTo(AgentErrorCatalogue.All.Select(e => e.Code), "every code of the catalogue has a row, and every row is a code");
        foreach (var row in rows)
        {
            var entry = AgentErrorCatalogue.Get(Docs.Unquote(row[0]));
            Docs.Unquote(row[1]).Should().Be(entry.Kind.ToString(), $"the kind of {entry.Code}");
            row[2].Should().Be(entry.Retryable ? "yes" : "no", $"whether a retry of {entry.Code} can succeed");
            row[3].Length.Should().BeGreaterThan(20, $"the row of {entry.Code} says what to do");
        }
    }

    // A table of a class's string constants: name, value and its documentation comment, in declaration order or the given order.
    private static string Constants(Type type, string what, bool skipHeader = false, Func<string, bool>? only = null, IReadOnlyList<string>? order = null)
    {
        var fields = type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (Value: (string)f.GetRawConstantValue()!, Field: f)).Where(f => only?.Invoke(f.Value) ?? true).ToList();
        if (order is not null)
        {
            fields = [.. fields.OrderBy(f => order.ToList().IndexOf(f.Value) is var i && i < 0 ? int.MaxValue : i)];
        }

        var text = new StringBuilder();
        if (!skipHeader)
        {
            text.Append(CultureInfo.InvariantCulture, $"| {what} | Meaning |\n|---|---|\n");
        }

        foreach (var (value, field) in fields)
        {
            text.Append(CultureInfo.InvariantCulture, $"| `{value}` | {ConfigurationReferenceTests.Clean(XmlDocs.Summary(field))} |\n");
        }

        return text.ToString();
    }

    private static IEnumerable<string> Values(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!);

    private static string Instruments()
    {
        var text = new StringBuilder("| Instrument | Kind | Unit | Meaning | Meter |\n|---|---|---|---|---|\n");
        foreach (var i in InstrumentList().OrderBy(i => i.Name, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"| `{i.Name}` | {i.Kind} | {(i.Unit.Length == 0 ? "—" : $"`{i.Unit}`")} | {Docs.Cell(i.Description)} | `{i.Meter}` |\n");
        }

        return text.ToString();
    }

    // The instruments the source creates: every Create<Kind><T>(name, unit, description) in src/, its name a literal or a constant.
    internal static IReadOnlyList<(string Name, string Kind, string Unit, string Description, string Meter)> InstrumentList()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(Docs.AgentsRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path: f, Text: File.ReadAllText(f))).ToList();
        var constants = sources.SelectMany(s => ConstantDeclaration().Matches(s.Text)).GroupBy(m => m.Groups["name"].Value).ToDictionary(g => g.Key, g => g.Select(m => m.Groups["value"].Value).ToList());
        var list = new List<(string, string, string, string, string)>();
        foreach (var (path, text) in sources)
        {
            foreach (Match m in Instrument().Matches(text))
            {
                var arguments = Arguments(m.Groups["args"].Value);
                var name = Resolve(arguments[0]);
                var unit = Named(arguments, "unit", 1) is { } u ? Literal(u) : string.Empty;
                var description = Named(arguments, "description", 2) is { } d ? Literal(d) : string.Empty;
                var meter = path.Contains("Stores.PostgreSql", StringComparison.Ordinal) ? "Prism.Agents.Stores.PostgreSql"
                    : path.Contains("Sandbox.Executor", StringComparison.Ordinal) ? "Prism.Agents.Sandbox.Executor" : PrismAgentsTelemetry.Name;
                list.Add((name, Kind(m.Groups["kind"].Value), unit, description, meter));
            }
        }

        list.Should().NotBeEmpty("the source creates instruments");
        return list;

        string Resolve(string argument)
        {
            if (argument.StartsWith('"'))
            {
                return Literal(argument);
            }

            var last = argument.Split('.')[^1];
            constants.TryGetValue(last, out var values).Should().BeTrue($"the instrument name {argument} is a constant of the source");
            return values!.First(v => v.StartsWith("prism.", StringComparison.Ordinal));
        }
    }

    private static string Kind(string create) => create switch
    {
        "Counter" => "counter",
        "Histogram" => "histogram",
        "UpDownCounter" => "up-down counter",
        "ObservableGauge" or "Gauge" => "gauge",
        _ => create,
    };

    private static string? Named(List<string> arguments, string name, int position)
    {
        var named = arguments.FirstOrDefault(a => a.StartsWith(name + ":", StringComparison.Ordinal));
        if (named is not null)
        {
            return named[(name.Length + 1)..].Trim();
        }

        return arguments.Count > position && !arguments[position].Contains(':', StringComparison.Ordinal) ? arguments[position] : null;
    }

    private static string Literal(string argument) => argument.Trim().Trim('"').Replace("\\\"", "\"", StringComparison.Ordinal);

    // Splits arguments at the commas outside a string literal.
    private static List<string> Arguments(string text)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"' && (i == 0 || text[i - 1] != '\\'))
            {
                quoted = !quoted;
            }

            if (c == ',' && !quoted)
            {
                list.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        list.Add(current.ToString().Trim());
        return list;
    }

    private static async Task<string> Help(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await PrismAgentsCli.RunAsync(args, output, error, new Dictionary<string, string?>(), TestContext.Current.CancellationToken);
        code.Should().Be(PrismAgentsCli.Success, $"prism-agents {string.Join(' ', args)} prints its help: {error}");
        return output.ToString().ReplaceLineEndings("\n");
    }

    [GeneratedRegex(@"^  (?<words>[a-z]+(?: [a-z]+)?)\s{2,}", RegexOptions.Multiline)]
    private static partial Regex HelpCommand();

    [GeneratedRegex(@"\.Create(?<kind>Counter|Histogram|UpDownCounter|ObservableGauge|ObservableCounter|ObservableUpDownCounter|Gauge)<\w+>\((?<args>[^;]*?)\);", RegexOptions.Singleline)]
    private static partial Regex Instrument();

    [GeneratedRegex(@"const string (?<name>\w+) = ""(?<value>[^""]+)""")]
    private static partial Regex ConstantDeclaration();
}

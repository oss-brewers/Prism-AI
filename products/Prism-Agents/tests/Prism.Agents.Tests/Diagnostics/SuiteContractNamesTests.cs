using System.Reflection;
using System.Text.RegularExpressions;
using Prism.Agents.Diagnostics;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: the names Prism-Agents uses are the suite contract's (PLT-10; design 11, section 1), read from the contract itself, section
/// 6 of the suite's architecture: the service namespace and name, the three suite attributes, the generative-AI conventions of model and tool
/// spans, the prefix of metric names and the root of configuration keys.</summary>
[Trait("Category", "Unit")]
public sealed partial class SuiteContractNamesTests
{
    [Fact]
    public void The_names_used_equal_the_suite_contracts()
    {
        var telemetry = Row("Telemetry names");
        var names = Quoted().Matches(telemetry).Select(m => m.Groups[1].Value).ToList();

        names.Should().Contain(PrismAgentsTelemetry.ServiceNamespace).And.Contain(PrismAgentsTelemetry.ServiceName);
        names.Should().Contain([Attributes.TenantId, Attributes.RunId, Attributes.SessionId]);
        // Draft 0.4 of the suite's architecture (2026-12-24) names the placeholder <component>, since Prism Gateway joined the three products.
        names.Should().Contain("prism.<component>.");
        MetricPrefix.Should().Be("prism.<component>.".Replace("<component>", "agents", StringComparison.Ordinal));
        telemetry.Should().Contain("generative AI conventions for model and tool spans");
        (Attributes.ToolName, Attributes.ToolCallId, Spans.ExecuteTool, Spans.InvokeAgent).Should().Be(("gen_ai.tool.name", "gen_ai.tool.call.id", "execute_tool", "invoke_agent"));

        Quoted().Matches(Row("Configuration")).Select(m => m.Groups[1].Value).Should().Contain("Prism:<Component>:");
        ConfigurationRoot.Should().Be("Prism:<Component>:".Replace("<Component>", "Agents", StringComparison.Ordinal)).And.Be(PrismAgentsOptions.SectionName + ":");
    }

    [Fact]
    public void Every_metric_starts_with_the_products_prefix_and_every_span_is_prism_agents_or_a_convention()
    {
        Constants(typeof(PrismAgentsTelemetryNames.Metrics)).Should().OnlyContain(n => n.StartsWith(MetricPrefix, StringComparison.Ordinal));
        Constants(typeof(PrismAgentsTelemetryNames.Spans)).Should().OnlyContain(n => n.StartsWith(MetricPrefix, StringComparison.Ordinal) || n == Spans.InvokeAgent || n == Spans.ExecuteTool);
        Constants(typeof(PrismAgentsTelemetryNames.Attributes)).Should().OnlyContain(n => n.StartsWith("prism.", StringComparison.Ordinal) || n.StartsWith("gen_ai.", StringComparison.Ordinal))
            .And.OnlyHaveUniqueItems();
    }

    private static List<string> Constants(Type type) =>
        [.. type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)];

    private static string Row(string topic)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "architecture", "prism-suite-architecture.md")).ReplaceLineEndings("\n");
        var start = text.IndexOf("## 6. The suite contract", StringComparison.Ordinal);
        return text[start..].Split('\n').First(l => l.StartsWith($"| {topic} |", StringComparison.Ordinal));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "design", "architecture", "prism-suite-architecture.md")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The suite contract (design/architecture/prism-suite-architecture.md) was not found above the test's directory.");
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex Quoted();
}

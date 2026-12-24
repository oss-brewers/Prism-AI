using System.Text.RegularExpressions;
using Prism.Agents.Diagnostics;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: nothing is sent to anyone (design 11, section 5; OBS-5): the core starts no listener and opens no port, references no
/// OpenTelemetry package and no exporter, and with no telemetry package there is nothing that could export. The telemetry package's own case,
/// that it adds sources and no exporter, is <c>Prism.Agents.OpenTelemetry.Tests</c>.</summary>
[Trait("Category", "Component")]
public sealed partial class NoDefaultExporterTests
{
    [Fact]
    public void The_core_starts_no_listener_and_opens_no_port()
    {
        foreach (var project in new[] { "Prism.Agents", "Prism.Agents.Abstractions" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(SourceRoot(), project), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                var text = File.ReadAllText(file);
                Listening().Matches(text).Select(m => m.Value).Should().BeEmpty($"{Path.GetFileName(file)} starts no listener, listens on no port and exports nothing");
            }
        }
    }

    [Fact]
    public void With_no_telemetry_package_there_is_no_export()
    {
        foreach (var assembly in new[] { typeof(PrismAgentsTelemetry).Assembly, typeof(PrismAgentsOptions).Assembly })
        {
            assembly.GetReferencedAssemblies().Select(a => a.Name).Should().NotContain(n => n != null && n.StartsWith("OpenTelemetry", StringComparison.Ordinal),
                "the core emits through System.Diagnostics only");
        }

        PrismAgentsTelemetry.ActivitySource.Name.Should().Be(PrismAgentsTelemetry.Name);
    }

    private static string SourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
            {
                return Path.Combine(directory.FullName, "src");
            }
        }

        throw new DirectoryNotFoundException("The solution root was not found above the test's directory.");
    }

    [GeneratedRegex(@"new\s+(ActivityListener|MeterListener|HttpListener|TcpListener|UdpClient)\b|AddActivityListener|\.Listen\(|\bExporter\b")]
    private static partial Regex Listening();
}

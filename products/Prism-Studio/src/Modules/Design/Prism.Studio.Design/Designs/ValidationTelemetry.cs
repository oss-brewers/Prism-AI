using System.Text.Json.Nodes;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Design.Designs;

/// <summary>A validation with its telemetry (L11, section 5; design 09, section 4): the span <c>studio.validate</c>, inside the request or the
/// publication, with the stage and the findings by severity, and the counter <c>prism.studio.validation.findings</c> by code and severity.</summary>
internal static class ValidationTelemetry
{
    /// <summary>Validates a document as <see cref="CanvasValidator"/> does, measured.</summary>
    public static ValidationReport Validate(JsonNode? document, ValidationContext context, string stage)
    {
        using var span = StudioTelemetry.Start(StudioTelemetry.Design, "studio.validate");
        var report = new CanvasValidator().Validate(document, context);
        Record(report.Findings, stage, span);
        return report;
    }

    /// <summary>Records findings: one count for each, by its code and severity, and the totals on the span where there is one.</summary>
    public static void Record(IReadOnlyCollection<Finding> findings, string stage, System.Diagnostics.Activity? span)
    {
        ArgumentNullException.ThrowIfNull(findings);
        foreach (var finding in findings)
        {
            StudioInstruments.ValidationFindings.Add(1, new KeyValuePair<string, object?>(StudioInstruments.CodeAttribute, finding.Code),
                new KeyValuePair<string, object?>("prism.studio.severity", Severity(finding.Severity)), new KeyValuePair<string, object?>("prism.studio.stage", stage));
        }

        span?.SetTag("prism.studio.stage", stage)
            .SetTag("prism.studio.findings.error", findings.Count(f => f.Severity == FindingSeverity.Error))
            .SetTag("prism.studio.findings.warning", findings.Count(f => f.Severity == FindingSeverity.Warning))
            .SetTag("prism.studio.findings.info", findings.Count(f => f.Severity == FindingSeverity.Info));
    }

    private static string Severity(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Error => "error",
        FindingSeverity.Warning => "warning",
        _ => "info",
    };
}

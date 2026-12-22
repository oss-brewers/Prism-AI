using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.Migration.Reporting;

/// <summary>What kind of finding an entry of the report is.</summary>
internal enum FindingKind
{
    /// <summary>Something worth knowing that needs nothing done.</summary>
    Note = 0,

    /// <summary>A setting, node, tool or reference with no equivalent; it was left out and is listed for a person to rebuild.</summary>
    Unmapped = 1,

    /// <summary>Something that was carried over differently, or that a person should check.</summary>
    Warning = 2,

    /// <summary>Something a person must do after the import, such as entering a credential or passing on an invitation.</summary>
    Action = 3,

    /// <summary>A step of the import that failed; a second run tries it again.</summary>
    Error = 4,
}

/// <summary>What happened to one planned step in a run.</summary>
internal enum StepOutcome
{
    /// <summary>The resource was made.</summary>
    Created = 0,

    /// <summary>The resource existed from an earlier run and was brought up to date.</summary>
    Updated = 1,

    /// <summary>The resource existed from an earlier run and nothing had changed.</summary>
    Unchanged = 2,

    /// <summary>The step failed.</summary>
    Failed = 3,

    /// <summary>The step was not tried, because a step it needs failed.</summary>
    Blocked = 4,

    /// <summary>The step was only planned: a plan run, or a dry run.</summary>
    Planned = 5,
}

/// <summary>One finding: what, about which resource of the source, and why.</summary>
/// <param name="Kind">What kind of finding it is.</param>
/// <param name="Area">The area: <c>export</c>, <c>user</c>, <c>dataset</c>, <c>agent</c> and so on.</param>
/// <param name="Subject">The resource, by the source's name and id.</param>
/// <param name="Message">What was found.</param>
internal sealed record Finding(FindingKind Kind, string Area, string Subject, string Message);

/// <summary>The outcome of one step.</summary>
/// <param name="Key">The step's key, the source's id with its kind.</param>
/// <param name="Kind">The kind of resource.</param>
/// <param name="Title">The resource as a person reads it.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="Target">The Prism-RAG id, when there is one.</param>
internal sealed record StepRecord(string Key, string Kind, string Title, StepOutcome Outcome, string? Target);

/// <summary>
/// The migration report (FR-MIG-002): every step with its outcome, and every finding: unmapped settings, nodes and tools,
/// what was carried over differently, what a person must do afterwards, and the failures. It renders as Markdown for a
/// person and as JSON for a program; neither holds a secret.
/// </summary>
internal sealed class MigrationReport
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    private readonly List<Finding> _findings = [];
    private readonly List<StepRecord> _steps = [];
    private readonly object _gate = new();

    /// <summary>The findings, in the order they were made.</summary>
    public IReadOnlyList<Finding> Findings
    {
        get
        {
            lock (_gate)
            {
                return [.. _findings];
            }
        }
    }

    /// <summary>The steps, in the order they ran.</summary>
    public IReadOnlyList<StepRecord> Steps
    {
        get
        {
            lock (_gate)
            {
                return [.. _steps];
            }
        }
    }

    /// <summary>The unmapped elements: every setting, node, tool or reference that has no equivalent.</summary>
    public IReadOnlyList<Finding> Unmapped => [.. Findings.Where(finding => finding.Kind == FindingKind.Unmapped)];

    /// <summary>Whether a step failed or was blocked.</summary>
    public bool HasFailures => Steps.Any(step => step.Outcome is StepOutcome.Failed or StepOutcome.Blocked);

    /// <summary>Adds a finding.</summary>
    public void Add(FindingKind kind, string area, string subject, string message)
    {
        lock (_gate)
        {
            _findings.Add(new Finding(kind, area, subject, message));
        }
    }

    /// <summary>Records a step's outcome.</summary>
    public void Record(StepRecord step)
    {
        lock (_gate)
        {
            _steps.Add(step);
        }
    }

    /// <summary>How many steps had each outcome, for each kind of resource.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<StepOutcome, int>> Counts() =>
        Steps.GroupBy(step => step.Kind, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyDictionary<StepOutcome, int>)group.GroupBy(step => step.Outcome).ToDictionary(outcome => outcome.Key, outcome => outcome.Count()),
                StringComparer.Ordinal);

    /// <summary>The report as JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(new { steps = Steps, findings = Findings, counts = Counts() }, _json);

    /// <summary>The report as Markdown, for a person.</summary>
    /// <param name="title">The heading, such as "Migration plan" or "Migration report".</param>
    public string ToMarkdown(string title)
    {
        var text = new StringBuilder();
        text.Append("# ").AppendLine(title).AppendLine();
        text.AppendLine("| Resource | Created | Updated | Unchanged | Planned | Failed | Blocked |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var (kind, counts) in Counts())
        {
            text.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {kind} | {counts.GetValueOrDefault(StepOutcome.Created)} | {counts.GetValueOrDefault(StepOutcome.Updated)} | {counts.GetValueOrDefault(StepOutcome.Unchanged)} | {counts.GetValueOrDefault(StepOutcome.Planned)} | {counts.GetValueOrDefault(StepOutcome.Failed)} | {counts.GetValueOrDefault(StepOutcome.Blocked)} |"));
        }

        Section(text, "Failures", FindingKind.Error, "A second run tries each of these again; what succeeded is not repeated.");
        Section(text, "To do after the import", FindingKind.Action, null);
        Section(text, "Not carried over (unmapped)", FindingKind.Unmapped, "Each element below has no equivalent in Prism-RAG and was left out; rebuild it by hand where it matters.");
        Section(text, "Carried over differently", FindingKind.Warning, null);
        Section(text, "Notes", FindingKind.Note, null);

        text.AppendLine().AppendLine("## Steps").AppendLine();
        text.AppendLine("| Resource | Source | Outcome | Prism-RAG id |");
        text.AppendLine("|---|---|---|---|");
        foreach (var step in Steps)
        {
            text.Append("| ").Append(step.Kind).Append(" | ").Append(Cell(step.Title)).Append(" | ").Append(Name(step.Outcome)).Append(" | ").Append(step.Target ?? string.Empty).AppendLine(" |");
        }

        return text.ToString();
    }

    private void Section(StringBuilder text, string heading, FindingKind kind, string? introduction)
    {
        var findings = Findings.Where(finding => finding.Kind == kind).ToList();
        if (findings.Count == 0)
        {
            return;
        }

        text.AppendLine().Append("## ").AppendLine(heading).AppendLine();
        if (introduction is not null)
        {
            text.AppendLine(introduction).AppendLine();
        }

        foreach (var finding in findings)
        {
            text.Append("- **").Append(finding.Area).Append("** ").Append(Cell(finding.Subject)).Append(": ").AppendLine(Cell(finding.Message));
        }
    }

    private static string Name(StepOutcome outcome) => outcome switch
    {
        StepOutcome.Created => "created",
        StepOutcome.Updated => "updated",
        StepOutcome.Unchanged => "unchanged",
        StepOutcome.Failed => "failed",
        StepOutcome.Blocked => "blocked",
        _ => "planned",
    };

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal);
}

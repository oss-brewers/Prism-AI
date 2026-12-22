using System.Globalization;
using System.Text.RegularExpressions;

namespace PrismRag.Deployment.Tests.Compliance;

/// <summary>A test the controls mapping links as evidence: a class, or one method of it, with the project when it is named.</summary>
/// <param name="Project">The test project, when the link names it (<c>PrismRag.Platform.Tests/WebhookTests</c>); null otherwise.</param>
/// <param name="Class">The class's name without its namespace.</param>
/// <param name="Method">The method, when the link names one.</param>
public sealed record TestLink(string? Project, string Class, string? Method)
{
    /// <summary>The link as the mapping writes it.</summary>
    public override string ToString() => $"{(Project is null ? string.Empty : Project + "/")}{Class}{(Method is null ? string.Empty : "." + Method)}";
}

/// <summary>One product control of the mapping: what the product does, the frameworks' controls it supports and its evidence.</summary>
/// <param name="Id">The control's id, <c>PC-nn</c>.</param>
/// <param name="Title">What the product does.</param>
/// <param name="Requirements">The product requirements it rests on.</param>
/// <param name="Iso">ISO/IEC 27001:2022 Annex A control identifiers.</param>
/// <param name="Soc2">SOC 2 trust services criteria identifiers.</param>
/// <param name="Gdpr">GDPR articles, where personal data is concerned.</param>
/// <param name="Tests">The tests that evidence it.</param>
/// <param name="Documents">The documents it links, as relative paths from the mapping.</param>
/// <param name="Procedures">Evidence that is a procedure rather than a test, as the mapping words it.</param>
public sealed record ProductControl(
    string Id,
    string Title,
    IReadOnlyList<string> Requirements,
    IReadOnlyList<string> Iso,
    IReadOnlyList<string> Soc2,
    IReadOnlyList<string> Gdpr,
    IReadOnlyList<TestLink> Tests,
    IReadOnlyList<string> Documents,
    IReadOnlyList<string> Procedures);

/// <summary>
/// The controls mapping of the evidence pack (WP-10.7), read from <c>docs/compliance/controls-mapping.md</c>: one table row
/// per product control, <c>| PC-nn | control | requirements | ISO/IEC 27001:2022 | SOC 2 | GDPR | evidence |</c>. The
/// evidence cell names tests in back-ticks (<c>`Class`</c>, <c>`Class.Method`</c> or <c>`Project/Class`</c>), documents as
/// links, and procedures after <c>Procedure:</c>. Only identifiers of the frameworks are written, never their text.
/// </summary>
public static partial class ControlsMapping
{
    /// <summary>The number of Annex A controls in each theme of ISO/IEC 27001:2022 (organisational, people, physical, technological).</summary>
    private static readonly Dictionary<int, int> _isoThemes = new() { [5] = 37, [6] = 8, [7] = 14, [8] = 34 };

    /// <summary>The number of criteria in each series of the SOC 2 trust services criteria (2017, points of focus revised 2022).</summary>
    private static readonly Dictionary<string, int[]> _soc2Series = new(StringComparer.Ordinal)
    {
        ["CC"] = [0, 5, 3, 4, 2, 3, 8, 5, 1, 2],
        ["A"] = [0, 3],
        ["C"] = [0, 2],
        ["PI"] = [0, 5],
        ["P"] = [0, 1, 1, 2, 3, 2, 7, 1, 1],
    };

    /// <summary>Reads the mapping's rows.</summary>
    public static IReadOnlyList<ProductControl> Parse(string markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        var controls = new List<ProductControl>();
        foreach (var line in markdown.ReplaceLineEndings("\n").Split('\n').Where(line => ControlRow().IsMatch(line)))
        {
            var cells = SplitRow(line);
            if (cells.Count != 7)
            {
                throw new FormatException($"A control's row has seven cells: {line}");
            }

            var evidence = cells[6];
            controls.Add(new ProductControl(
                cells[0],
                cells[1],
                Identifiers(cells[2]),
                Identifiers(cells[3]),
                Identifiers(cells[4]),
                Identifiers(cells[5]),
                [.. Code().Matches(evidence).Select(match => TestReference().Match(match.Groups[1].Value)).Where(match => match.Success)
                    .Select(match => new TestLink(match.Groups["project"].Success ? match.Groups["project"].Value : null, match.Groups["class"].Value, match.Groups["method"].Success ? match.Groups["method"].Value : null))],
                [.. Link().Matches(evidence).Select(match => match.Groups[1].Value)],
                [.. Procedure().Matches(evidence).Select(match => match.Groups[1].Value.Trim())]));
        }

        return controls;
    }

    /// <summary>What is wrong with a framework identifier: null when it names a control the framework has.</summary>
    public static string? CheckIso(string id)
    {
        var match = IsoId().Match(id);
        return match.Success && _isoThemes.TryGetValue(Number(match, "theme"), out var count) && Number(match, "control") is var control && control >= 1 && control <= count
            ? null
            : $"{id} is not an Annex A control of ISO/IEC 27001:2022 (A.5.1–A.5.37, A.6.1–A.6.8, A.7.1–A.7.14, A.8.1–A.8.34)";
    }

    /// <summary>What is wrong with a SOC 2 criterion: null when the trust services criteria have it.</summary>
    public static string? CheckSoc2(string id)
    {
        var match = Soc2Id().Match(id);
        return match.Success && _soc2Series.TryGetValue(match.Groups["series"].Value, out var counts) && Number(match, "group") is var group && group >= 1 && group < counts.Length
            && Number(match, "point") is var point && point >= 1 && point <= counts[group]
            ? null
            : $"{id} is not a criterion of the SOC 2 trust services criteria";
    }

    /// <summary>What is wrong with a GDPR reference: null for an article of the regulation, with its paragraph and point.</summary>
    public static string? CheckGdpr(string id)
    {
        var match = GdprId().Match(id);
        return match.Success && Number(match, "article") is >= 1 and <= 99 ? null : $"{id} is not an article of the GDPR written as `Art. 5(1)(f)`";
    }

    private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static List<string> SplitRow(string line) =>
        [.. line.Trim().Trim('|').Split('|').Select(cell => cell.Trim())];

    // The identifiers of a cell, separated by commas; a dash for none.
    private static List<string> Identifiers(string cell) =>
        cell is "—" or "-" or "" ? [] : [.. cell.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    [GeneratedRegex(@"^\|\s*PC-\d{2}\s*\|")]
    private static partial Regex ControlRow();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex Code();

    [GeneratedRegex(@"^(?:(?<project>PrismRag\.[A-Za-z0-9.]+)/)?(?<class>[A-Z][A-Za-z0-9]*)(?:\.(?<method>[A-Za-z0-9_]+))?$")]
    private static partial Regex TestReference();

    [GeneratedRegex(@"\]\(([^)#\s]+)(?:#[^)]*)?\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"Procedure:\s*([^;]+)")]
    private static partial Regex Procedure();

    [GeneratedRegex(@"^A\.(?<theme>\d)\.(?<control>\d{1,2})$")]
    private static partial Regex IsoId();

    [GeneratedRegex(@"^(?<series>CC|A|C|PI|P)(?<group>\d)\.(?<point>\d)$")]
    private static partial Regex Soc2Id();

    [GeneratedRegex(@"^Art\. (?<article>\d{1,2})(?:\(\d{1,2}\))?(?:\([a-z]\))?$")]
    private static partial Regex GdprId();
}

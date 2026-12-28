using System.Globalization;
using System.Text.Json.Serialization;
using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;

namespace Prism.Studio.Operate.Usage;

/// <summary>Which runs' usage to count (design 09, section 2.3: tests are shown apart).</summary>
public enum UsageMode
{
    /// <summary>Every call, with the part of tests said apart.</summary>
    All,

    /// <summary>Every call except those of test and evaluation runs.</summary>
    Live,

    /// <summary>The calls of test and evaluation runs only.</summary>
    Test,
}

/// <summary>The dimensions usage is grouped by (design 09, section 2.3): Prism Gateway's, read from its ledger, and Studio's two, by app and by
/// design and version, made by joining the ledger's run tag with the run's link.</summary>
public static class UsageDimensions
{
    /// <summary>Studio's grouping by app.</summary>
    public const string App = "app";

    /// <summary>Studio's grouping by design and the version run.</summary>
    public const string Design = "design";

    /// <summary>The UTC day.</summary>
    public const string Day = "day";

    /// <summary>The model, <c>connection/model</c>.</summary>
    public const string Model = "model";

    /// <summary>The person, by the ledger's user tag; <c>person</c> is the same.</summary>
    public const string User = "user";

    /// <summary>The run, by the ledger's run tag.</summary>
    public const string Run = "run";

    /// <summary>The workspace: an operator's grouping, across workspaces.</summary>
    public const string Workspace = "workspace";

    /// <summary>The most dimensions one request groups by.</summary>
    public const int Most = 3;

    // The wire name of each of Prism Gateway's dimensions and its name in the ledger's sums.
    private static readonly Dictionary<string, string> Gateway = new(StringComparer.Ordinal)
    {
        [Day] = "Day",
        [Model] = "Model",
        ["connection"] = "Connection",
        ["feature"] = "Feature",
        ["kind"] = "Kind",
        ["outcome"] = "Outcome",
        [User] = "User",
        ["session"] = "Session",
        [Run] = "Run",
        ["agent"] = "Agent",
    };

    /// <summary>The dimensions a workspace's usage is grouped by.</summary>
    public static IReadOnlyList<string> OfWorkspace { get; } = [.. Gateway.Keys.Order(StringComparer.Ordinal).Prepend(Design).Prepend(App)];

    /// <summary>The dimensions an operator's usage across workspaces is grouped by: the workspace and the ledger's own, but not Studio's, whose
    /// links each workspace keeps to itself.</summary>
    public static IReadOnlyList<string> AcrossWorkspaces { get; } = [Workspace, Day, Model, "connection", "feature", "kind", "outcome"];

    /// <summary>Whether a dimension is one of Studio's, made from the runs' links.</summary>
    public static bool IsStudios(string dimension) => dimension is App or Design;

    /// <summary>The ledger's name of a dimension: Prism Gateway's, or <c>Tenant</c> for the workspace.</summary>
    public static string LedgerName(string dimension) => dimension == Workspace ? "Tenant" : Gateway[dimension];

    /// <summary>Reads the dimensions of a request, separated by commas: known, distinct and at most <see cref="Most"/>; the fallback when none is
    /// given.</summary>
    public static Result<IReadOnlyList<string>> Parse(string? by, string fallback, IReadOnlyList<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        var names = (string.IsNullOrWhiteSpace(by) ? fallback : by)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.ToLowerInvariant() is "person" ? User : n.ToLowerInvariant())
            .ToList();
        var unknown = names.Where(n => !allowed.Contains(n)).ToList();
        if (unknown.Count > 0 || names.Count == 0)
        {
            return UsageErrors.Invalid("by", $"Usage is grouped by one of: {string.Join(", ", allowed)}; not '{string.Join(", ", unknown)}'.");
        }

        if (names.Count != names.Distinct(StringComparer.Ordinal).Count() || names.Count > Most)
        {
            return UsageErrors.Invalid("by", $"Usage is grouped by at most {Most} different dimensions.");
        }

        return names;
    }
}

/// <summary>Sums of tokens, calls and cost, as the API shows them (STU-OPS-2). A cost is a decimal string. <see cref="Cost"/> is null when any call
/// had no price, which is never shown as zero; <see cref="PricedCost"/> is what the calls that had one cost.</summary>
public record UsageFigures
{
    /// <summary>The cost, when every call had a price; null otherwise. Written even when null, so that an unknown cost reads as <c>null</c>
    /// and not as a missing field (the host leaves out other null fields).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? Cost { get; init; }

    /// <summary>The cost of the calls that had a price, which leaves out those that did not; null when none had one.</summary>
    public string? PricedCost { get; init; }

    /// <summary>Calls.</summary>
    public long Calls { get; init; }

    /// <summary>Input tokens.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; init; }

    /// <summary>Calls whose price is unknown: their cost is in neither figure.</summary>
    public long UnpricedCalls { get; init; }
}

/// <summary>One group of usage: its key and what a person reads, its sums, and the part of them that tests made.</summary>
/// <param name="Key">The group's value: a model, an app's slug, a design's slug and version, a day; <c>other</c> for calls of runs Studio has no
/// link for, <c>none</c> for calls without the tag grouped by.</param>
/// <param name="Label">What a person reads.</param>
public sealed record UsageSumView(string Key, string Label) : UsageFigures
{
    /// <summary>The day, when grouped by day.</summary>
    public string? Day { get; init; }

    /// <summary>The group's value of each dimension, when grouped by more than one.</summary>
    public IReadOnlyDictionary<string, string>? Group { get; init; }

    /// <summary>The currency of the costs.</summary>
    public string? Currency { get; init; }

    /// <summary>The part of these sums that test and evaluation runs made; null where it cannot be told, across workspaces.</summary>
    public UsageFigures? Tests { get; init; }
}

/// <summary>Adds up the ledger's sums: an unknown cost stays unknown however much is added to it.</summary>
public sealed class UsageTally
{
    private decimal _priced;
    private bool _anyPriced;

    /// <summary>Calls.</summary>
    public long Calls { get; private set; }

    /// <summary>Input tokens.</summary>
    public long InputTokens { get; private set; }

    /// <summary>Output tokens.</summary>
    public long OutputTokens { get; private set; }

    /// <summary>Calls without a price.</summary>
    public long UnpricedCalls { get; private set; }

    /// <summary>The cost when every call had a price; null otherwise. Nothing used costs zero.</summary>
    public decimal? Cost => UnpricedCalls > 0 ? null : _anyPriced ? _priced : Calls == 0 ? 0m : null;

    /// <summary>The cost of the calls that had a price; null when none had one.</summary>
    public decimal? PricedCost => _anyPriced ? _priced : null;

    /// <summary>Adds one of the ledger's sums.</summary>
    public void Add(UsageSumRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Calls += row.Calls;
        InputTokens += row.InputTokens;
        OutputTokens += row.OutputTokens;
        UnpricedCalls += row.UnpricedCalls;

        // A plane that reports no priced part reports the cost of a group whose calls all had a price.
        if ((row.PricedCost ?? (row.UnpricedCalls == 0 ? row.Cost : null)) is { } priced)
        {
            _priced += priced;
            _anyPriced = true;
        }
    }

    /// <summary>The sums as the API shows them.</summary>
    public UsageFigures ToFigures() => new()
    {
        Cost = UsageMoney.Format(Cost),
        PricedCost = UsageMoney.Format(PricedCost),
        Calls = Calls,
        InputTokens = InputTokens,
        OutputTokens = OutputTokens,
        UnpricedCalls = UnpricedCalls,
    };
}

/// <summary>A group as it is being added up: its values and labels by dimension, everything, and the part that tests made.</summary>
/// <param name="Keys">The group's value of each dimension.</param>
/// <param name="Labels">What a person reads of each.</param>
public sealed record UsageGroup(IReadOnlyList<string> Keys, IReadOnlyList<string> Labels)
{
    /// <summary>Everything the group used.</summary>
    public UsageTally All { get; } = new();

    /// <summary>What test and evaluation runs used.</summary>
    public UsageTally Tests { get; } = new();
}

/// <summary>The groups of a period, and their total.</summary>
/// <param name="Groups">The groups, by their keys in order.</param>
/// <param name="Total">The total.</param>
public sealed record UsageFold(IReadOnlyList<UsageGroup> Groups, UsageGroup Total);

/// <summary>Usage grouped by Studio from the ledger's sums by run (T11.3): pure, so that every grouping is checked without a ledger or a database.
/// Each sum of the ledger is counted in exactly one group, so that every grouping adds up to the ledger's total.</summary>
public static class UsageFolding
{
    /// <summary>The key of calls of runs Studio has no link for, and of calls without a run.</summary>
    public const string Other = "other";

    /// <summary>The key of calls without the tag grouped by, or of runs without an app.</summary>
    public const string None = "none";

    /// <summary>The ledger's dimensions to sum by for Studio's dimensions: the run, always, which tells tests apart and joins the links, and each
    /// of the ledger's own among those asked.</summary>
    public static IReadOnlyList<string> LedgerDimensions(IReadOnlyList<string> dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        return [.. dimensions.Where(d => !UsageDimensions.IsStudios(d)).Append(UsageDimensions.Run).Select(UsageDimensions.LedgerName).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The runs the sums name, in pages for <see cref="IUsageRuns"/>.</summary>
    public static IEnumerable<IReadOnlyList<string>> RunPages(IReadOnlyList<UsageSumRow> sums, int pageSize = IUsageRuns.PageSize)
    {
        ArgumentNullException.ThrowIfNull(sums);
        return sums.Select(s => s.Group.GetValueOrDefault("Run")).Where(r => !string.IsNullOrEmpty(r)).Select(r => r!).Distinct(StringComparer.Ordinal)
            .Chunk(pageSize).Select(page => (IReadOnlyList<string>)page);
    }

    /// <summary>Groups the ledger's sums by run into the dimensions asked, with the runs' links, keeping only the calls the mode counts. A run
    /// without a link is counted under <see cref="Other"/> by app and by design, and as no test. A label, given a dimension and a key, names what
    /// the ledger knows by an identifier, such as a person; null leaves the key.</summary>
    public static UsageFold Fold(IReadOnlyList<UsageSumRow> sums, IReadOnlyList<string> dimensions, IReadOnlyDictionary<string, UsageRunFacts> runs, UsageMode mode,
        Func<string, string, string?>? label = null)
    {
        ArgumentNullException.ThrowIfNull(sums);
        ArgumentNullException.ThrowIfNull(dimensions);
        ArgumentNullException.ThrowIfNull(runs);
        var groups = new Dictionary<string, UsageGroup>(StringComparer.Ordinal);
        var total = new UsageGroup([], []);
        foreach (var sum in sums)
        {
            var run = sum.Group.GetValueOrDefault("Run");
            var facts = string.IsNullOrEmpty(run) ? null : runs.GetValueOrDefault(run);
            var test = facts?.Mode is RunMode.Test or RunMode.Evaluation;
            if ((mode == UsageMode.Live && test) || (mode == UsageMode.Test && !test))
            {
                continue;
            }

            var keys = new string[dimensions.Count];
            var labels = new string[dimensions.Count];
            for (var i = 0; i < dimensions.Count; i++)
            {
                (keys[i], labels[i]) = KeyOf(dimensions[i], sum, facts);
                labels[i] = label?.Invoke(dimensions[i], keys[i]) ?? labels[i];
            }

            var id = string.Join('\u001f', keys);
            if (!groups.TryGetValue(id, out var group))
            {
                groups[id] = group = new UsageGroup(keys, labels);
            }

            Count(group, sum, test);
            Count(total, sum, test);
        }

        return new UsageFold([.. groups.Values.OrderBy(g => string.Join('\u001f', g.Keys), StringComparer.Ordinal)], total);
    }

    /// <summary>Groups an operator's sums across workspaces, which name no run: nothing is told apart as a test.</summary>
    public static UsageFold FoldAcross(IReadOnlyList<UsageSumRow> sums, IReadOnlyList<string> dimensions) => Fold(sums, dimensions, new Dictionary<string, UsageRunFacts>(), UsageMode.All);

    /// <summary>A group as the API shows it, with the currency of its costs; the total when it has no keys. Grouped by more than one dimension,
    /// its key joins the values with <c>|</c>.</summary>
    public static UsageSumView View(UsageGroup group, IReadOnlyList<string> dimensions, string? currency, bool withTests = true)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(dimensions);
        var figures = group.All.ToFigures();
        var total = group.Keys.Count == 0;
        var day = dimensions.ToList().IndexOf(UsageDimensions.Day);
        return new UsageSumView(total ? "total" : string.Join('|', group.Keys), total ? "Total" : string.Join(" · ", group.Labels))
        {
            Cost = figures.Cost,
            PricedCost = figures.PricedCost,
            Calls = figures.Calls,
            InputTokens = figures.InputTokens,
            OutputTokens = figures.OutputTokens,
            UnpricedCalls = figures.UnpricedCalls,
            Currency = currency,
            Tests = withTests ? group.Tests.ToFigures() : null,
            Day = !total && day >= 0 ? group.Keys[day] : null,
            Group = !total && dimensions.Count > 1 ? Enumerable.Range(0, dimensions.Count).ToDictionary(i => dimensions[i], i => group.Keys[i], StringComparer.Ordinal) : null,
        };
    }

    private static void Count(UsageGroup group, UsageSumRow sum, bool test)
    {
        group.All.Add(sum);
        if (test)
        {
            group.Tests.Add(sum);
        }
    }

    private static (string Key, string Label) KeyOf(string dimension, UsageSumRow sum, UsageRunFacts? facts)
    {
        switch (dimension)
        {
            case UsageDimensions.App:
                return facts is null ? (Other, "Other")
                    : facts.App is null ? (None, "Without an app")
                    : (facts.AppSlug ?? facts.App.Value.ToString("D"), facts.AppName ?? facts.AppSlug ?? facts.App.Value.ToString("D"));
            case UsageDimensions.Design:
                if (facts is null)
                {
                    return (Other, "Other");
                }

                var slug = facts.DesignSlug ?? facts.Design.ToString("D");
                var name = facts.DesignName ?? slug;
                return facts.Version is { } version
                    ? ($"{slug}@{version.ToString(CultureInfo.InvariantCulture)}", $"{name} v{version.ToString(CultureInfo.InvariantCulture)}")
                    : ($"{slug}@draft", $"{name} (draft)");
            default:
                var value = sum.Group.GetValueOrDefault(UsageDimensions.LedgerName(dimension));
                return string.IsNullOrEmpty(value) ? (None, "None") : (value, value);
        }
    }
}

/// <summary>Costs as the API writes them: decimal strings in the invariant culture, without trailing zeros.</summary>
public static class UsageMoney
{
    /// <summary>A cost; null for an unknown one.</summary>
    public static string? Format(decimal? value) => value?.ToString("0.############", CultureInfo.InvariantCulture);
}

/// <summary>The refusals of the usage routes.</summary>
internal static class UsageErrors
{
    public static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

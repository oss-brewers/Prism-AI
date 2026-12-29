using System.Globalization;
using System.Text;
using Prism.Studio.Apps;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Usage;

/// <summary>What a usage route is asked: a period, the dimensions, which runs, and a page.</summary>
public sealed record UsageQuery
{
    /// <summary>From, inclusive: a date or an instant; 30 days before the end when left out.</summary>
    public string? From { get; init; }

    /// <summary>To, inclusive: a date, which means the whole of that day, or an instant; now when left out.</summary>
    public string? To { get; init; }

    /// <summary>The dimensions, separated by commas.</summary>
    public string? By { get; init; }

    /// <summary><c>all</c>, <c>live</c> or <c>test</c>.</summary>
    public string? Mode { get; init; }

    /// <summary>The cursor of the next page.</summary>
    public string? Cursor { get; init; }

    /// <summary>The page's size.</summary>
    public int? Limit { get; init; }
}

/// <summary>A quota of T8.1 beside what was used of it in its current period, and what remains (STU-OPS-2).</summary>
/// <param name="Name"><c>TokensPerDay</c>, <c>TokensPerMonth</c>, <c>CostPerDay</c> or <c>CostPerMonth</c>.</param>
/// <param name="Limit">The limit in force: the lower of the operator's assignment and the workspace's own cap.</param>
/// <param name="Used">What has been used in the period.</param>
/// <param name="Remaining">What remains of the period's limit; zero when it is used up.</param>
/// <param name="Unit"><c>tokens</c>, or the currency.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="PeriodEnd">The day after the period's last.</param>
public sealed record UsageQuotaView(string Name, decimal Limit, decimal Used, decimal Remaining, string Unit, DateOnly PeriodStart, DateOnly PeriodEnd)
{
    /// <summary>The operator's assignment, when there is one.</summary>
    public decimal? Operator { get; init; }

    /// <summary>The workspace's own cap, when it set one.</summary>
    public decimal? Workspace { get; init; }
}

/// <summary>A workspace's usage summed by one or more dimensions over a period, with the total, the part of tests, and the quotas beside it.</summary>
/// <param name="By">The dimensions, separated by commas.</param>
/// <param name="From">From, inclusive.</param>
/// <param name="To">To, exclusive.</param>
/// <param name="Mode">Which runs were counted.</param>
/// <param name="Currency">The currency of every cost.</param>
/// <param name="Rows">The groups.</param>
/// <param name="Total">Their total, which is the ledger's for the period; a total that includes an unknown cost has a null cost and says how many
/// calls had no price.</param>
public sealed record UsageSumsView(string By, DateTimeOffset From, DateTimeOffset To, string Mode, string Currency, IReadOnlyList<UsageSumView> Rows, UsageSumView Total)
{
    /// <summary>The quotas with what was used of them; null when the caller may not read them or the gateway did not answer.</summary>
    public IReadOnlyList<UsageQuotaView>? Quotas { get; init; }
}

/// <summary>Usage and cost (T11.3; design 09, section 2.3; STU-OPS-1, STU-OPS-2, STU-OPS-5): read from Prism Gateway's ledger through the model
/// plane and nothing else. Studio's groupings by app and by design join the ledger's sums by run with the runs' links, a page of runs at a time,
/// and never copy the ledger. A workspace's administrators and owner read its usage; the deployment's operator reads every workspace's.</summary>
public sealed class UsageService(IEnumerable<IModelPlane> models, IWorkspaceContext workspace, IEnumerable<IUsageRuns> links, IEnumerable<IUserDirectory> directory, TimeProvider time)
{
    /// <summary>The longest period one request reads.</summary>
    public static readonly TimeSpan LongestPeriod = TimeSpan.FromDays(400);

    /// <summary>The subject's prefix of a person in the ledger's user tag.</summary>
    private const string UserPrefix = "user:";

    /// <summary>A workspace's usage grouped by the dimensions asked, by day when none is, a page at a time in the order of the groups' keys.</summary>
    public async Task<Result<Page<UsageSumView>>> SeriesAsync(UsageQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var read = await ReadWorkspaceAsync(query, UsageDimensions.Day, ct);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var (fold, dimensions, currency, _) = read.Value;
        var page = Paged([.. fold.Groups.Select(g => UsageFolding.View(g, dimensions, currency))], query);
        return page;
    }

    /// <summary>A workspace's usage summed by the dimensions asked, by model when none is, with the total and the quotas.</summary>
    public async Task<Result<UsageSumsView>> SumsAsync(UsageQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var read = await ReadWorkspaceAsync(query, UsageDimensions.Model, ct);
        if (read.IsFailure)
        {
            return read.Error!;
        }

        var (fold, dimensions, currency, period) = read.Value;
        var (Lines, Currency) = await QuotasAsync(ct);
        currency ??= Currency ?? "USD";
        return new UsageSumsView(string.Join(',', dimensions), period.From, period.To, Mode(query.Mode).Value.ToString().ToLowerInvariant(), currency,
            [.. fold.Groups.Select(g => UsageFolding.View(g, dimensions, currency))], UsageFolding.View(fold.Total, dimensions, currency))
        {
            Quotas = Lines,
        };
    }

    /// <summary>Usage across every workspace, for the deployment's operator, by workspace when no dimension is asked. Prism Gateway checks its
    /// own permission for the sum and audits it.</summary>
    public async Task<Result<Page<UsageSumView>>> AcrossAsync(Guid operatorId, UsageQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var dimensions = UsageDimensions.Parse(query.By, UsageDimensions.Workspace, UsageDimensions.AcrossWorkspaces);
        if (dimensions.IsFailure)
        {
            return dimensions.Error!;
        }

        var period = Period(query.From, query.To, time.GetUtcNow());
        if (period.IsFailure)
        {
            return period.Error!;
        }

        if (!string.IsNullOrEmpty(query.Mode) && query.Mode != "all")
        {
            return UsageErrors.Invalid("mode", "Across workspaces, tests cannot be told apart: each workspace keeps its runs to itself.");
        }

        if (models.FirstOrDefault() is not { } plane)
        {
            return NoPlane();
        }

        var by = Operator(operatorId);
        var sums = await plane.SumUsageAsync(by, new UsageSumRequest
        {
            From = period.Value.From,
            To = period.Value.To,
            GroupBy = [.. dimensions.Value.Select(UsageDimensions.LedgerName)],
            AllWorkspaces = true,
        }, ct);
        var fold = UsageFolding.FoldAcross(sums, dimensions.Value);
        var currency = sums.Select(s => s.Currency).FirstOrDefault(c => c is not null);
        return Paged([.. fold.Groups.Select(g => UsageFolding.View(g, dimensions.Value, currency, withTests: false))], query);
    }

    /// <summary>The principal of the deployment's operator for a sum across workspaces: a system caller, as Prism Gateway's authoriser in Studio's
    /// host requires for a call across tenants, named after the person for its audit record.</summary>
    public static Principal Operator(Guid operatorId) =>
        new Principal(OperatorWorkspace, UserPrefix + operatorId.ToString("D"), PrincipalKind.System).WithPermissions(PermissionMap.ForSystem("operator", PermissionMap.Gateway));

    /// <summary>The workspace a call across workspaces names, which Prism Gateway does not read for it.</summary>
    public static WorkspaceId OperatorWorkspace { get; } = new("operator");

    /// <summary>Groups as CSV, with a header and, when given, the total last: an unknown cost is an empty field, never zero, and a value that a
    /// spreadsheet would take for a formula is quoted as text.</summary>
    public static string Csv(IEnumerable<UsageSumView> rows, UsageSumView? total, string currency)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var csv = new StringBuilder("key,label,cost,priced_cost,currency,calls,input_tokens,output_tokens,unpriced_calls,test_cost,test_calls\n");
        foreach (var row in total is null ? rows : rows.Append(total))
        {
            csv.AppendJoin(',', Field(row.Key), Field(row.Label), row.Cost ?? string.Empty, row.PricedCost ?? string.Empty, Field(currency),
                    Number(row.Calls), Number(row.InputTokens), Number(row.OutputTokens), Number(row.UnpricedCalls), row.Tests?.Cost ?? string.Empty,
                    row.Tests is null ? string.Empty : Number(row.Tests.Calls))
                .Append('\n');
        }

        return csv.ToString();
    }

    /// <summary>The quotas in force with what was used of each in its current period: the lower of the operator's assignment and the workspace's cap.</summary>
    public static IReadOnlyList<UsageQuotaView> Quotas(ModelQuotas assigned, ModelQuotaLimits? cap, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assigned);
        var today = Day(now);
        var month = new DateOnly(today.Year, today.Month, 1);
        var lines = new List<UsageQuotaView>();
        foreach (var kind in QuotaKinds)
        {
            var given = Limit(assigned, kind);
            var own = cap is null ? null : Limit(cap, kind);
            if ((given is null ? own : own is null ? given : Math.Min(given.Value, own.Value)) is not { } limit)
            {
                continue;
            }

            var daily = kind.EndsWith("PerDay", StringComparison.Ordinal);
            var (start, end) = daily ? (today, today.AddDays(1)) : (month, month.AddMonths(1));
            var used = assigned.Used.Where(u => u.Kind == kind && u.PeriodStart >= start).Sum(u => u.Used);
            lines.Add(new UsageQuotaView(kind, limit, used, Math.Max(0m, limit - used), kind.StartsWith("Cost", StringComparison.Ordinal) ? assigned.Currency ?? "USD" : "tokens", start, end)
            {
                Operator = given,
                Workspace = own,
            });
        }

        return lines;
    }

    /// <summary>Reads a period: each end a date or an instant; a date as the end means the whole of that day.</summary>
    public static Result<(DateTimeOffset From, DateTimeOffset To)> Period(string? from, string? to, DateTimeOffset now)
    {
        DateTimeOffset end;
        if (string.IsNullOrWhiteSpace(to))
        {
            end = now;
        }
        else if (DateOnly.TryParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDay))
        {
            end = Midnight(lastDay.AddDays(1));
        }
        else if (DateTimeOffset.TryParse(to, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant))
        {
            end = instant;
        }
        else
        {
            return UsageErrors.Invalid("to", "The end of the period is a date (yyyy-MM-dd) or an instant.");
        }

        DateTimeOffset start;
        if (string.IsNullOrWhiteSpace(from))
        {
            start = Midnight(Day(end.AddDays(-30)));
        }
        else if (DateOnly.TryParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var firstDay))
        {
            start = Midnight(firstDay);
        }
        else if (DateTimeOffset.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var instant))
        {
            start = instant;
        }
        else
        {
            return UsageErrors.Invalid("from", "The start of the period is a date (yyyy-MM-dd) or an instant.");
        }

        if (start >= end)
        {
            return UsageErrors.Invalid("from", "The period starts before it ends.");
        }

        return end - start > LongestPeriod
            ? UsageErrors.Invalid("from", $"A period is at most {LongestPeriod.TotalDays.ToString(CultureInfo.InvariantCulture)} days.")
            : (start.ToUniversalTime(), end.ToUniversalTime());
    }

    private static readonly string[] QuotaKinds = ["TokensPerDay", "TokensPerMonth", "CostPerDay", "CostPerMonth"];

    private async Task<Result<(UsageFold Fold, IReadOnlyList<string> Dimensions, string? Currency, (DateTimeOffset From, DateTimeOffset To) Period)>> ReadWorkspaceAsync(
        UsageQuery query, string fallback, CancellationToken ct)
    {
        if (Reader() is { } refused)
        {
            return refused;
        }

        var dimensions = UsageDimensions.Parse(query.By, fallback, UsageDimensions.OfWorkspace);
        if (dimensions.IsFailure)
        {
            return dimensions.Error!;
        }

        var mode = Mode(query.Mode);
        if (mode.IsFailure)
        {
            return mode.Error!;
        }

        var period = Period(query.From, query.To, time.GetUtcNow());
        if (period.IsFailure)
        {
            return period.Error!;
        }

        if (models.FirstOrDefault() is not { } plane)
        {
            return NoPlane();
        }

        // The ledger's sums by run and the dimensions of its own that were asked; then the runs' links, a page at a time.
        var by = workspace.RequirePrincipal();
        var sums = await plane.SumUsageAsync(by, new UsageSumRequest
        {
            From = period.Value.From,
            To = period.Value.To,
            GroupBy = UsageFolding.LedgerDimensions(dimensions.Value),
        }, ct);
        var facts = new Dictionary<string, UsageRunFacts>(StringComparer.Ordinal);
        if (links.FirstOrDefault() is { } reader)
        {
            foreach (var page in UsageFolding.RunPages(sums))
            {
                foreach (var (run, found) in await reader.FindAsync(by.Workspace, page, ct))
                {
                    facts[run] = found;
                }
            }
        }

        var people = dimensions.Value.Contains(UsageDimensions.User) ? await PeopleAsync(sums, ct) : null;
        var fold = UsageFolding.Fold(sums, dimensions.Value, facts, mode.Value, people is null ? null : (dimension, key) =>
            dimension == UsageDimensions.User && people.TryGetValue(key, out var name) ? name : null);
        return (fold, dimensions.Value, sums.Select(s => s.Currency).FirstOrDefault(c => c is not null), period.Value);
    }

    // The names of the people the ledger's user tags name, from the directory; a tag that names no one is shown as it is.
    private async Task<IReadOnlyDictionary<string, string>> PeopleAsync(IReadOnlyList<UsageSumRow> sums, CancellationToken ct)
    {
        var ids = sums.Select(s => s.Group.GetValueOrDefault("User"))
            .Select(u => u is not null && u.StartsWith(UserPrefix, StringComparison.Ordinal) && Guid.TryParse(u.AsSpan(UserPrefix.Length), out var id) ? id : (Guid?)null)
            .OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0 || directory.FirstOrDefault() is not { } people)
        {
            return new Dictionary<string, string>();
        }

        var found = await people.FindAsync(ids, ct);
        return found.ToDictionary(p => UserPrefix + p.Key.ToString("D"), p => string.IsNullOrWhiteSpace(p.Value.Name) ? p.Value.Email : p.Value.Name, StringComparer.Ordinal);
    }

    private async Task<(IReadOnlyList<UsageQuotaView>? Lines, string? Currency)> QuotasAsync(CancellationToken ct)
    {
        if (models.FirstOrDefault() is not { } plane)
        {
            return (null, null);
        }

        var by = workspace.RequirePrincipal();
        try
        {
            var assigned = await plane.GetQuotasAsync(by, ct);
            var settings = await plane.GetSettingsAsync(by, ct);
            return (Quotas(assigned, settings?.Value.Quotas, time.GetUtcNow()), assigned.Currency);
        }
        catch (PlaneException)
        {
            // The sums stand without the quotas: a gateway that will not say them does not hide what was spent.
            return (null, null);
        }
    }

    private Error? Reader()
    {
        if (workspace.Principal is null)
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to read the workspace's usage.");
        }

        return workspace.Holds(Permission.ViewUsage) ? null : StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads the workspace's usage.");
    }

    private static Result<UsageMode> Mode(string? mode) => mode switch
    {
        null or "" or "all" => UsageMode.All,
        "live" => UsageMode.Live,
        "test" => UsageMode.Test,
        _ => UsageErrors.Invalid("mode", "The mode is all, live or test."),
    };

    private static Page<UsageSumView> Paged(IReadOnlyList<UsageSumView> rows, UsageQuery query)
    {
        var limit = Math.Clamp(query.Limit ?? 200, 1, 1000);
        var offset = Offset(query.Cursor);
        var page = rows.Skip(offset).Take(limit).ToList();
        var next = offset + page.Count < rows.Count ? Convert.ToBase64String(Encoding.UTF8.GetBytes("o:" + (offset + page.Count).ToString(CultureInfo.InvariantCulture))) : null;
        return new Page<UsageSumView>(page, next, rows.Count);
    }

    private static int Offset(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            return text.StartsWith("o:", StringComparison.Ordinal) && int.TryParse(text.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : 0;
        }
        catch (FormatException)
        {
            return 0;
        }
    }

    private static decimal? Limit(ModelQuotaLimits limits, string kind) => kind switch
    {
        "TokensPerDay" => limits.TokensPerDay,
        "TokensPerMonth" => limits.TokensPerMonth,
        "CostPerDay" => limits.CostPerDay,
        _ => limits.CostPerMonth,
    };

    private static decimal? Limit(ModelQuotas limits, string kind) => kind switch
    {
        "TokensPerDay" => limits.TokensPerDay,
        "TokensPerMonth" => limits.TokensPerMonth,
        "CostPerDay" => limits.CostPerDay,
        _ => limits.CostPerMonth,
    };

    /// <summary>The UTC day of an instant.</summary>
    public static DateOnly Day(DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        return new DateOnly(utc.Year, utc.Month, utc.Day);
    }

    /// <summary>The start of a UTC day.</summary>
    public static DateTimeOffset Midnight(DateOnly day) => new(day.Year, day.Month, day.Day, 0, 0, 0, TimeSpan.Zero);

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Field(string value)
    {
        var text = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return text.AsSpan().IndexOfAny(",\"\n\r") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    private static Error NoPlane() => StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no model plane, which reads usage from Prism Gateway's ledger.");
}

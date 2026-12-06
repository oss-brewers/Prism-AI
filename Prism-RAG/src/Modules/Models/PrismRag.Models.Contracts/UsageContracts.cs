namespace PrismRag.Models.Contracts;

/// <summary>The stable codes of the usage report's errors.</summary>
public static class UsageErrorCodes
{
    /// <summary>The period is not a period: its end comes before its start, or it is longer than a year.</summary>
    public const string RangeInvalid = "usage.range_invalid";
}

/// <summary>One line of a usage report: a day's use of one model by one feature for one user, or a day's documents uploaded and pages parsed.</summary>
/// <param name="Day">The day, in UTC.</param>
/// <param name="Feature">The feature, such as <c>chat</c>, or empty when none was named.</param>
/// <param name="Provider">The provider.</param>
/// <param name="Instance">The provider instance, or empty when it is not known.</param>
/// <param name="Model">The model, or empty when the work was not a model call.</param>
/// <param name="UserId">The user, or null for the platform's own work.</param>
/// <param name="Calls">The calls.</param>
/// <param name="Failures">The calls that failed or were cancelled.</param>
/// <param name="InputTokens">The tokens sent.</param>
/// <param name="OutputTokens">The tokens received.</param>
/// <param name="CachedTokens">The tokens served from the provider's cache.</param>
/// <param name="ReasoningTokens">The tokens spent reasoning.</param>
/// <param name="DurationMilliseconds">The time the calls took together.</param>
/// <param name="Documents">The documents uploaded (FR-ADM-006).</param>
/// <param name="Pages">The pages parsed.</param>
/// <param name="StorageBytes">The bytes of the documents uploaded.</param>
public sealed record UsageReportLine(
    DateOnly Day,
    string Feature,
    string Provider,
    string Instance,
    string Model,
    Guid? UserId,
    long Calls,
    long Failures,
    long InputTokens,
    long OutputTokens,
    long CachedTokens,
    long ReasoningTokens,
    long DurationMilliseconds,
    long Documents = 0,
    long Pages = 0,
    long StorageBytes = 0);

/// <summary>The sums of a usage report.</summary>
/// <param name="Calls">The calls.</param>
/// <param name="Failures">The calls that failed or were cancelled.</param>
/// <param name="InputTokens">The tokens sent.</param>
/// <param name="OutputTokens">The tokens received.</param>
/// <param name="CachedTokens">The tokens served from the provider's cache.</param>
/// <param name="ReasoningTokens">The tokens spent reasoning.</param>
/// <param name="DurationMilliseconds">The time the calls took together.</param>
/// <param name="Documents">The documents uploaded.</param>
/// <param name="Pages">The pages parsed.</param>
/// <param name="StorageBytes">The bytes of the documents uploaded.</param>
public sealed record UsageTotals(long Calls, long Failures, long InputTokens, long OutputTokens, long CachedTokens, long ReasoningTokens, long DurationMilliseconds, long Documents = 0, long Pages = 0, long StorageBytes = 0);

/// <summary>A workspace's use over a period (FR-MOD-014, FR-ADM-006): a line per day, feature, model and user, with the documents and pages, and the totals.</summary>
/// <param name="From">The first day of the period.</param>
/// <param name="To">The last day of the period.</param>
/// <param name="Lines">The lines, by day, then feature, model and user.</param>
/// <param name="Totals">The sums of the lines.</param>
public sealed record UsageReportResponse(DateOnly From, DateOnly To, IReadOnlyList<UsageReportLine> Lines, UsageTotals Totals);

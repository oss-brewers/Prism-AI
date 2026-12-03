using System.Globalization;
using System.Text.RegularExpressions;

namespace PrismRag.Plugins.Compilation;

/// <summary>How precisely a date is known.</summary>
public enum DateGranularity
{
    /// <summary>A day.</summary>
    Day = 0,

    /// <summary>A month.</summary>
    Month = 1,

    /// <summary>A year.</summary>
    Year = 2,
}

/// <summary>
/// A date as an ISO range: its first and last day, and how precisely it is known. A year runs from its first to its last
/// day; a range from the first day of its start to the last day of its end. Dates sort by their first day, then the more
/// precise first, so that "May 2023" comes after "1 May 2023" and before "2 May 2023" is decided by day.
/// </summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Granularity">How precisely the start is known.</param>
public sealed record NormalisedDate(DateOnly Start, DateOnly End, DateGranularity Granularity)
{
    /// <summary>
    /// The date as ISO 8601: a day, a month or a year, or two of them joined by a solidus for a range, its end as precise
    /// as its start unless it ends within a month or a year.
    /// </summary>
    public string Iso => End == EndOf(Start, Granularity) ? Format(Start, Granularity) : $"{Format(Start, Granularity)}/{Format(End, EndGranularity)}";

    private DateGranularity EndGranularity =>
        Granularity == DateGranularity.Year && End == EndOf(End, DateGranularity.Year) ? DateGranularity.Year
        : Granularity != DateGranularity.Day && End == EndOf(End, DateGranularity.Month) ? DateGranularity.Month
        : DateGranularity.Day;

    /// <summary>The chronological order of dates: by first day, the more precise first, then by last day.</summary>
    public static IComparer<NormalisedDate> Chronological { get; } = Comparer<NormalisedDate>.Create((left, right) =>
        left.Start != right.Start ? left.Start.CompareTo(right.Start)
        : left.Granularity != right.Granularity ? left.Granularity.CompareTo(right.Granularity)
        : left.End.CompareTo(right.End));

    private static DateOnly EndOf(DateOnly date, DateGranularity granularity) => granularity switch
    {
        DateGranularity.Day => date,
        DateGranularity.Month => new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month)),
        _ => new DateOnly(date.Year, 12, 31),
    };

    private static string Format(DateOnly date, DateGranularity granularity) => granularity switch
    {
        DateGranularity.Day => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateGranularity.Month => date.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy", CultureInfo.InvariantCulture),
    };
}

/// <summary>
/// Normalises the date expressions events are written with (design document 05, section 13.2, the timeline): full dates
/// in ISO, day-month-year and month-day-year forms (a numeric date is read day first unless its first number cannot be a
/// day), month and year, a year alone, a decade, and a range of any two of these. An expression relative to an unknown
/// "now" (yesterday, last year, three weeks ago) gives nothing.
/// </summary>
public static partial class DateNormalizer
{
    // The words of an expression relative to a "now" this normaliser does not know.
    private static readonly HashSet<string> _relative = new(StringComparer.Ordinal) { "YESTERDAY", "TODAY", "TOMORROW", "AGO", "LAST", "NEXT", "THIS", "RECENTLY", "SOON", "NOW", "PREVIOUS", "COMING" };

    private static readonly string[] _months = ["JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER"];

    /// <summary>The date an expression names, or null when it names none this normaliser reads.</summary>
    public static NormalisedDate? Normalise(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return null;
        }

        var text = Spaces().Replace(LoneStop().Replace(expression.Trim().ToUpperInvariant().Replace(',', ' '), " "), " ").Trim();
        if (text.Split(' ').Any(_relative.Contains))
        {
            return null;
        }

        if (Single(text) is { } single)
        {
            return single;
        }

        // A range: two dates joined by a dash, "to", "until" or "and", with "from" or "between" before them. Each joint
        // is tried, as a dash is also within a date; a partial start, such as "3 May" in "3 May to 5 June 2021", takes
        // the year of the end.
        foreach (Match joint in RangeJoint().Matches(text))
        {
            var left = RangeStart().Replace(text[..joint.Index], string.Empty);
            var right = text[(joint.Index + joint.Length)..];
            var to = Single(right);
            var from = Single(left) ?? (to is null ? null : Single(left, to));
            if (from is not null && to is not null && to.End >= from.Start)
            {
                return new NormalisedDate(from.Start, to.End, from.Granularity);
            }
        }

        return null;
    }

    // One date, with the year of a date given for a partial one such as "3 May" in "3 May to 5 June 2021".
    private static NormalisedDate? Single(string text, NormalisedDate? context = null)
    {
        text = text.Trim();
        Match match;
        if ((match = Iso().Match(text)).Success)
        {
            return Day(Number(match, "y"), Number(match, "m"), Number(match, "d"));
        }

        if ((match = IsoMonth().Match(text)).Success)
        {
            return Month(Number(match, "y"), Number(match, "m"));
        }

        if ((match = Numeric().Match(text)).Success)
        {
            var (first, second, year) = (Number(match, "a"), Number(match, "b"), Year(Number(match, "y")));
            // Day first, as written in most of the world, unless the first number cannot be a day of a month.
            return first > 12 || second <= 12 ? Day(year, second, first) : Day(year, first, second);
        }

        if ((match = DayMonthYear().Match(text)).Success && MonthOf(match.Groups["m"].Value) is { } dayFirstMonth)
        {
            return Day(Year(Number(match, "y")), dayFirstMonth, Number(match, "d"));
        }

        if ((match = MonthDayYear().Match(text)).Success && MonthOf(match.Groups["m"].Value) is { } monthFirst)
        {
            return Day(Year(Number(match, "y")), monthFirst, Number(match, "d"));
        }

        if ((match = MonthYear().Match(text)).Success && MonthOf(match.Groups["m"].Value) is { } month)
        {
            return Month(Year(Number(match, "y")), month);
        }

        if (context is null && (match = DayMonth().Match(text)).Success)
        {
            return null;
        }

        if (context is not null && (match = DayMonth().Match(text)).Success && MonthOf(match.Groups["m"].Value) is { } partial)
        {
            return Day(context.Start.Year, partial, Number(match, "d"));
        }

        if ((match = Decade().Match(text)).Success)
        {
            var start = Number(match, "y");
            return new NormalisedDate(new DateOnly(start, 1, 1), new DateOnly(start + 9, 12, 31), DateGranularity.Year);
        }

        if ((match = YearOnly().Match(text)).Success)
        {
            var year = Number(match, "y");
            return new NormalisedDate(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), DateGranularity.Year);
        }

        return null;
    }

    private static NormalisedDate? Day(int year, int month, int day) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new NormalisedDate(new DateOnly(year, month, day), new DateOnly(year, month, day), DateGranularity.Day)
            : null;

    private static NormalisedDate? Month(int year, int month) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12
            ? new NormalisedDate(new DateOnly(year, month, 1), new DateOnly(year, month, DateTime.DaysInMonth(year, month)), DateGranularity.Month)
            : null;

    private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    // A two-digit year is of this century up to 49, and of the last one from 50.
    private static int Year(int year) => year >= 100 ? year : year < 50 ? 2000 + year : 1900 + year;

    private static int? MonthOf(string name)
    {
        var index = Array.FindIndex(_months, month => month == name || (name.Length >= 3 && month.StartsWith(name, StringComparison.Ordinal)));
        return index < 0 ? null : index + 1;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // A full stop that is not between two digits, as after an abbreviated month.
    [GeneratedRegex(@"(?<!\d)\.|\.(?!\d)")]
    private static partial Regex LoneStop();

    [GeneratedRegex(@"\s*(?:–|—|-)\s*| (?:TO|UNTIL|TILL|AND|THROUGH) ")]
    private static partial Regex RangeJoint();

    [GeneratedRegex(@"^(?:FROM|BETWEEN)\s+")]
    private static partial Regex RangeStart();

    [GeneratedRegex(@"^(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})$")]
    private static partial Regex Iso();

    [GeneratedRegex(@"^(?<y>\d{4})-(?<m>\d{1,2})$")]
    private static partial Regex IsoMonth();

    [GeneratedRegex(@"^(?<a>\d{1,2})[/.](?<b>\d{1,2})[/.](?<y>\d{2}|\d{4})$")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"^(?:THE )?(?<d>\d{1,2})(?:ST|ND|RD|TH)?(?: OF)? (?<m>[A-Z]{3,9}) (?<y>\d{4})$")]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"^(?<m>[A-Z]{3,9}) (?<d>\d{1,2})(?:ST|ND|RD|TH)? (?<y>\d{4})$")]
    private static partial Regex MonthDayYear();

    [GeneratedRegex(@"^(?:IN )?(?<m>[A-Z]{3,9}) (?:OF )?(?<y>\d{4})$")]
    private static partial Regex MonthYear();

    [GeneratedRegex(@"^(?<d>\d{1,2})(?:ST|ND|RD|TH)?(?: OF)? (?<m>[A-Z]{3,9})$")]
    private static partial Regex DayMonth();

    [GeneratedRegex(@"^(?:THE )?(?<y>\d{3}0)S$")]
    private static partial Regex Decade();

    [GeneratedRegex(@"^(?:IN )?(?<y>\d{4})$")]
    private static partial Regex YearOnly();
}

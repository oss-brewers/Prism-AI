using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace PrismRag.SharedKernel;

/// <summary>
/// Argument checks in two flavours. The plain methods throw, for mistakes by the programmer. The
/// <c>Require…</c> methods return a <see cref="Result{T}"/> with a <see cref="ValidationError"/>, for values
/// that come from a caller and may legitimately be wrong.
/// </summary>
public static class Guard
{
    /// <summary>Returns <paramref name="value"/>, or throws when it is null.</summary>
    public static T NotNull<T>([NotNull] T? value, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(value, name);
        return value;
    }

    /// <summary>Returns <paramref name="value"/>, or throws when it is null, empty or white space.</summary>
    public static string NotEmpty([NotNull] string? value, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }

    /// <summary>Returns <paramref name="value"/>, or throws when it is null or has no elements.</summary>
    public static IReadOnlyCollection<T> HasItems<T>(
        [NotNull] IReadOnlyCollection<T>? value,
        [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        return value.Count == 0 ? throw new ArgumentException("The collection must not be empty.", name) : value;
    }

    /// <summary>Returns <paramref name="value"/>, or throws when it lies outside the inclusive range.</summary>
    public static T InRange<T>(T value, T minimum, T maximum, [CallerArgumentExpression(nameof(value))] string? name = null)
        where T : IComparable<T>
    {
        return IsInRange(value, minimum, maximum)
            ? value
            : throw new ArgumentOutOfRangeException(name, value, RangeMessage(minimum, maximum));
    }

    /// <summary>Returns <paramref name="value"/>, or throws when it is null or longer than <paramref name="maximum"/> characters.</summary>
    public static string MaxLength([NotNull] string? value, int maximum, [CallerArgumentExpression(nameof(value))] string? name = null)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        return value.Length > maximum ? throw new ArgumentException(LengthMessage(maximum), name) : value;
    }

    /// <summary>Returns <paramref name="value"/>, or a validation failure for <paramref name="field"/> when it is null.</summary>
    public static Result<T> RequireNotNull<T>(T? value, string field)
        where T : class =>
        value is null ? new ValidationError(field, "A value is required.") : value;

    /// <summary>Returns <paramref name="value"/>, or a validation failure for <paramref name="field"/> when it is null, empty or white space.</summary>
    public static Result<string> RequireNotEmpty(string? value, string field) =>
        string.IsNullOrWhiteSpace(value) ? new ValidationError(field, "A value is required.") : value;

    /// <summary>Returns <paramref name="value"/>, or a validation failure for <paramref name="field"/> when it lies outside the inclusive range.</summary>
    public static Result<T> RequireInRange<T>(T value, T minimum, T maximum, string field)
        where T : IComparable<T> =>
        IsInRange(value, minimum, maximum) ? value : new ValidationError(field, RangeMessage(minimum, maximum));

    /// <summary>Returns <paramref name="value"/>, or a validation failure for <paramref name="field"/> when it is null or too long.</summary>
    public static Result<string> RequireMaxLength(string? value, int maximum, string field)
    {
        if (value is null)
        {
            return new ValidationError(field, "A value is required.");
        }

        return value.Length > maximum ? new ValidationError(field, LengthMessage(maximum)) : value;
    }

    private static bool IsInRange<T>(T value, T minimum, T maximum)
        where T : IComparable<T> =>
        value.CompareTo(minimum) >= 0 && value.CompareTo(maximum) <= 0;

    private static string RangeMessage<T>(T minimum, T maximum) =>
        string.Create(CultureInfo.InvariantCulture, $"The value must be between {minimum} and {maximum}.");

    private static string LengthMessage(int maximum) =>
        string.Create(CultureInfo.InvariantCulture, $"The value must be at most {maximum} characters long.");
}

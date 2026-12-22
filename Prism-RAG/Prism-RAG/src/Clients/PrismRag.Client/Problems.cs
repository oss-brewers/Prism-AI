using PrismRag.Client.Generated.Models;

namespace PrismRag.Client;

/// <summary>Reads the problem documents the API answers a failure with.</summary>
public static class Problems
{
    /// <summary>
    /// Describes a failure for a person: the detail or title, the stable code, the messages by field and the trace id
    /// to quote, such as <c>Check the fields. (validation.failed) name: Enter a name. [trace 4bf9…]</c>.
    /// </summary>
    /// <param name="problem">The problem the API answered with.</param>
    /// <returns>One line.</returns>
    public static string Describe(this Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var parts = new List<string> { problem.Detail ?? problem.Title ?? $"The request failed with {problem.ResponseStatusCode}." };
        if (problem.Code is { Length: > 0 } code)
        {
            parts.Add($"({code})");
        }

        foreach (var (field, messages) in FieldErrors(problem))
        {
            parts.Add($"{field}: {string.Join(" ", messages)}");
        }

        if (problem.TraceId is { Length: > 0 } trace)
        {
            parts.Add($"[trace {trace}]");
        }

        return string.Join(' ', parts);
    }

    /// <summary>The messages of a validation failure by field, empty for any other failure.</summary>
    /// <param name="problem">The problem the API answered with.</param>
    /// <returns>The messages of each field.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> FieldErrors(this Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        var errors = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (field, value) in problem.Errors?.AdditionalData ?? new Dictionary<string, object>())
        {
            errors[field] = value switch
            {
                string single => [single],
                IEnumerable<object> many => [.. many.Select(item => item.ToString() ?? string.Empty)],
                _ => [value.ToString() ?? string.Empty],
            };
        }

        return errors;
    }
}

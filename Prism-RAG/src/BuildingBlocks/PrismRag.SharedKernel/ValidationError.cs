using System.Collections.ObjectModel;

namespace PrismRag.SharedKernel;

/// <summary>
/// A <see cref="ErrorKind.Validation"/> error that says which fields are wrong and why. The messages are
/// grouped by field, in the order the failures were reported.
/// </summary>
public sealed record ValidationError : Error
{
    /// <summary>The code used when the caller does not supply a more specific one.</summary>
    public const string DefaultCode = "validation.failed";

    private const string DefaultMessage = "One or more values are not valid.";

    /// <summary>Creates a validation error from field and message pairs. A field may appear more than once.</summary>
    public ValidationError(IEnumerable<KeyValuePair<string, string>> failures, string code = DefaultCode, string message = DefaultMessage)
        : base(code, ErrorKind.Validation, message)
    {
        ArgumentNullException.ThrowIfNull(failures);

        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (field, failure) in failures)
        {
            if (!grouped.TryGetValue(field, out var messages))
            {
                messages = [];
                grouped.Add(field, messages);
            }

            messages.Add(failure);
        }

        Errors = new ReadOnlyDictionary<string, IReadOnlyList<string>>(
            grouped.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value.AsReadOnly(), StringComparer.Ordinal));
    }

    /// <summary>Creates a validation error for one field.</summary>
    public ValidationError(string field, string message)
        : this([new KeyValuePair<string, string>(field, message)])
    {
    }

    /// <summary>The messages for each field that failed validation.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Errors { get; }

    /// <inheritdoc />
    public bool Equals(ValidationError? other) =>
        base.Equals(other)
        && Errors.Count == other.Errors.Count
        && Errors.All(pair => other.Errors.TryGetValue(pair.Key, out var messages) && pair.Value.SequenceEqual(messages, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Errors.Count);
}

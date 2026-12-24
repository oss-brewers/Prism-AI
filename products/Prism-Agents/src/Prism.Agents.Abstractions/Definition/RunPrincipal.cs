using Prism.Agents.Internal;

namespace Prism.Agents;

/// <summary>The end user a run acts for (design 09, section 6; SEC-6): an identifier, a name to show, and the claims the host chooses to pass.
/// Every tool receives it; the model never sees it.</summary>
/// <param name="Id">The user.</param>
public sealed record RunPrincipal(UserId Id)
{
    private readonly IReadOnlyDictionary<string, string> _claims = new Dictionary<string, string>();

    /// <summary>A name to show.</summary>
    public string? DisplayName { get; init; }

    /// <summary>The claims the host passes, by type.</summary>
    public IReadOnlyDictionary<string, string> Claims { get => _claims; init => _claims = Frozen.Map(value); }

    /// <inheritdoc />
    public bool Equals(RunPrincipal? other) =>
        other is not null && Id == other.Id && string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal) && Frozen.SameMap(Claims, other.Claims);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, DisplayName);
}

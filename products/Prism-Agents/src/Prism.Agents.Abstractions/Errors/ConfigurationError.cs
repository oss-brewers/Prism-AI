namespace Prism.Agents;

/// <summary>One failure of validation: which setting, what is wrong with it, and what would be valid (design 01, section 7; EXT-3).</summary>
/// <param name="Code">The error code, such as <c>limits.above_ceiling</c>.</param>
/// <param name="Setting">The configuration key, such as <c>Prism:Agents:Limits:MaxSteps</c>.</param>
/// <param name="Message">What is wrong, with the value found.</param>
/// <param name="Fix">What would be valid.</param>
public sealed record ConfigurationError(string Code, string Setting, string Message, string Fix)
{
    /// <inheritdoc />
    public override string ToString() => $"{Setting}: {Message} {Fix}";
}

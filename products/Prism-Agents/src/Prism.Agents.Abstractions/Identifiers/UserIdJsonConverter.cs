namespace Prism.Agents;

/// <summary>The JSON form of a <see cref="UserId"/>: its text.</summary>
internal sealed class UserIdJsonConverter : IdentifierJsonConverter<UserId>
{
    protected override bool TryParse(string? text, out UserId value, out string? reason)
    {
        reason = UserId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(UserId value) => value.Value;
}

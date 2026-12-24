namespace Prism.Agents;

/// <summary>The JSON form of a <see cref="SessionId"/>: its text.</summary>
internal sealed class SessionIdJsonConverter : IdentifierJsonConverter<SessionId>
{
    protected override bool TryParse(string? text, out SessionId value, out string? reason)
    {
        reason = SessionId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(SessionId value) => value.Value;
}

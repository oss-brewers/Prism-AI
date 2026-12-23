namespace Prism.Agents;

/// <summary>The JSON form of a <see cref="RunId"/>: its text.</summary>
internal sealed class RunIdJsonConverter : IdentifierJsonConverter<RunId>
{
    protected override bool TryParse(string? text, out RunId value, out string? reason)
    {
        reason = RunId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(RunId value) => value.Value;
}

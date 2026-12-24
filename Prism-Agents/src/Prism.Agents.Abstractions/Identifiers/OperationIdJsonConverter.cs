namespace Prism.Agents;

/// <summary>Writes an <see cref="OperationId"/> as its text.</summary>
internal sealed class OperationIdJsonConverter : IdentifierJsonConverter<OperationId>
{
    protected override bool TryParse(string? text, out OperationId value, out string? reason)
    {
        reason = OperationId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(OperationId value) => value.Value;
}

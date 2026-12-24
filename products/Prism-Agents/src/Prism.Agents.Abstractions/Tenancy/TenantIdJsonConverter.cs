namespace Prism.Agents.Tenancy;

/// <summary>The JSON form of a <see cref="TenantId"/>: its text. The reserved tenant <c>$system</c> is read back as <see cref="TenantId.System"/>,
/// so that a store can keep the system chain; a resolver never reads JSON.</summary>
internal sealed class TenantIdJsonConverter : IdentifierJsonConverter<TenantId>
{
    protected override bool TryParse(string? text, out TenantId value, out string? reason)
    {
        if (string.Equals(text, TenantId.System.Value, StringComparison.Ordinal))
        {
            (value, reason) = (TenantId.System, null);
            return true;
        }

        reason = TenantId.Check(text);
        value = reason is null ? new(text!) : default;
        return reason is null;
    }

    protected override string Format(TenantId value) => value.Value;
}

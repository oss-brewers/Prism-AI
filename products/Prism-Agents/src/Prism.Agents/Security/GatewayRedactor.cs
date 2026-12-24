using Prism.Agents.Tenancy;
using GatewayRedaction = Prism.Gateway.Hosting;

namespace Prism.Agents.Security;

/// <summary>Prism Gateway's redactor, over the host's redactor of Prism-Agents (design 05, section 7; design 09, section 9): the gateway's
/// optional redaction of outbound text, which <c>Prism:Gateway:Redaction:Outbound</c> turns on, uses the purpose <see cref="RedactionPurpose.ModelCall"/>,
/// and the gateway's captured telemetry the purpose <see cref="RedactionPurpose.Telemetry"/>. A tenant the gateway names that is not one of
/// Prism-Agents (its system tenant) is passed as none.</summary>
internal sealed class GatewayRedactor(IRedactor inner) : GatewayRedaction.IRedactor
{
    public string Redact(string text, GatewayRedaction.RedactionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var purpose = context.Purpose == GatewayRedaction.RedactionPurpose.Telemetry ? RedactionPurpose.Telemetry : RedactionPurpose.ModelCall;
        TenantId? tenant = TenantId.TryParse(context.Tenant, out var parsed) ? parsed : null;
        return inner.Redact(text, new RedactionContext(purpose, tenant));
    }
}

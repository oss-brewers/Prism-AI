using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway.Testing;
using GatewayHosting = Prism.Gateway.Hosting;

namespace Prism.Agents.Testing;

/// <summary>What a cassette passes before it is written (design 13, section 4; WP-8.6): the host's redactor, for persistence, on every text
/// recorded; then Prism Gateway's patterns of known secrets, which stop the recording where one is still found.</summary>
internal static class CassetteHygiene
{
    /// <summary>The message of a recording that met what looks like a secret.</summary>
    public const string SecretFound = "the recording was stopped: an exchange holds what looks like a secret. Remove it from the prompt, the tool or its result, or register a redactor that removes it.";

    public static bool HoldsSecret(string text) => RecordingChatClient.SecretPattern().IsMatch(text);

    /// <summary>A value with every string in it redacted.</summary>
    public static JsonNode? Redact(JsonNode? node, IRedactor? redactor, TenantId? tenant)
    {
        if (redactor is null || node is null)
        {
            return node;
        }

        return node switch
        {
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Redact(p.Value, redactor, tenant)))),
            JsonArray a => new JsonArray([.. a.Select(i => Redact(i, redactor, tenant))]),
            JsonValue v when v.GetValueKind() == JsonValueKind.String => JsonValue.Create(redactor.Redact(v.GetValue<string>(), new RedactionContext(RedactionPurpose.Persistence, tenant))),
            _ => node.DeepClone(),
        };
    }

    /// <summary>Prism-Agents' redactor behind Prism Gateway's, for the gateway's recording client: whatever the gateway's purpose, a cassette is
    /// written to disk, so the text is redacted as for persistence.</summary>
    public sealed class GatewayRedactor(IRedactor redactor, TenantId tenant) : GatewayHosting.IRedactor
    {
        public string Redact(string text, GatewayHosting.RedactionContext context) => redactor.Redact(text, new RedactionContext(RedactionPurpose.Persistence, tenant));
    }
}

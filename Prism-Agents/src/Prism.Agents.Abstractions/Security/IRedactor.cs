namespace Prism.Agents.Security;

/// <summary>Redacts text for a purpose (design 09, section 9; SEC-8). A host registers its own; when none is registered, nothing is redacted,
/// and the host says so when it starts. The stores call it with <see cref="RedactionPurpose.Persistence"/> before content is written; a redactor
/// that throws refuses the write, so that content it could not redact is never stored (SEC-9).</summary>
public interface IRedactor
{
    /// <summary>Redacts a text.</summary>
    /// <param name="text">The text: a string value of content, such as a message's text or a string inside a tool's arguments.</param>
    /// <param name="context">The purpose and the tenant.</param>
    /// <returns>The redacted text; the same text when nothing needs redacting.</returns>
    string Redact(string text, RedactionContext context);
}

/// <summary>Why text is redacted, and for whom (design 09, section 9).</summary>
/// <param name="Purpose">The purpose.</param>
/// <param name="Tenant">The tenant; null for text of no tenant.</param>
public sealed record RedactionContext(RedactionPurpose Purpose, Tenancy.TenantId? Tenant);

/// <summary>Where redacted text goes (design 09, section 9).</summary>
public enum RedactionPurpose
{
    /// <summary>Content about to be written to a store (SEC-8): messages, responses, tool arguments once their call has run, results, output,
    /// session state.</summary>
    Persistence,

    /// <summary>Content about to be put on a span (OBS-4).</summary>
    Telemetry,

    /// <summary>Content about to be written to a log record.</summary>
    Logging,

    /// <summary>Text about to be sent to a model: used only by Prism Gateway's optional redaction of outbound text, and off by default.</summary>
    ModelCall,
}

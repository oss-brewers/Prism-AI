using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>The places where content passes the host's redactor, each with its purpose (design 09, section 9; SEC-8), and what each does when the
/// redactor fails (SEC-9):
/// <list type="bullet">
/// <item><see cref="RedactionPurpose.Persistence"/>: before a store writes content, by the stores themselves through <see cref="ContentProtector"/>;
/// the write is refused with <c>redaction.failed</c>.</item>
/// <item><see cref="RedactionPurpose.Telemetry"/> and <see cref="RedactionPurpose.Logging"/>: before content is put on a span or a log record
/// (WP-8.1); the content is left out.</item>
/// <item><see cref="RedactionPurpose.ModelCall"/>: before a tool's result enters the history a model is sent, where an agent masks results (WP-2.4),
/// and in Prism Gateway's redaction of outbound text, through <see cref="GatewayRedactor"/>; the result is refused with <c>redaction.failed</c>.</item>
/// </list>
/// No other place calls the redactor.</summary>
internal static class RedactionPoints
{
    /// <summary>What is put on a span or a log record in place of content that the redactor failed on.</summary>
    public const string Withheld = "[withheld: redaction failed]";

    /// <summary>Content about to be put on a span: redacted, or withheld when the redactor fails.</summary>
    public static string? ForTelemetry(IRedactor? redactor, TenantId? tenant, string? text) => Quiet(redactor, RedactionPurpose.Telemetry, tenant, text);

    /// <summary>Content about to be written to a log record: redacted, or withheld when the redactor fails.</summary>
    public static string? ForLogging(IRedactor? redactor, TenantId? tenant, string? text) => Quiet(redactor, RedactionPurpose.Logging, tenant, text);

    /// <summary>A tool's result about to enter the history a model is sent.</summary>
    /// <exception cref="AgentException"><c>redaction.failed</c> when the redactor fails.</exception>
    public static string ForModelCall(IRedactor? redactor, TenantId tenant, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (redactor is null)
        {
            return text;
        }

        try
        {
            return redactor.Redact(text, new RedactionContext(RedactionPurpose.ModelCall, tenant)) ?? throw new InvalidOperationException("The redactor returned null.");
        }
        catch (Exception exception)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RedactionFailed,
                $"The redactor ({redactor.GetType().Name}) failed with {exception.GetType().Name}; the result did not enter the history (SEC-9)."));
        }
    }

    private static string? Quiet(IRedactor? redactor, RedactionPurpose purpose, TenantId? tenant, string? text)
    {
        if (redactor is null || text is null)
        {
            return text;
        }

        try
        {
            return redactor.Redact(text, new RedactionContext(purpose, tenant)) ?? Withheld;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Withheld;
        }
    }
}

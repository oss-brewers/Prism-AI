using System.ComponentModel;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Tools.Email;

[assembly: PrismRagPlugin(typeof(EmailToolPlugin))]

namespace PrismRag.Plugins.Tools.Email;

/// <summary>Sending email from an agent (FR-TOOL-001): a tool with an effect, which waits for approval by default.</summary>
public sealed class EmailToolPlugin() : PrismRagPluginBase(PluginId, "Email tool", PortId.AgentTool)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "tools.email";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<ISmtpSender, SmtpSender>();
        builder.AddToolProvider<SendEmailToolProvider>();
    }
}

/// <summary>An SMTP server's settings, as a tool credential of the kind <c>smtp</c> holds them, as JSON.</summary>
/// <param name="Host">The server.</param>
/// <param name="Port">Its port.</param>
/// <param name="From">The address mail is sent from.</param>
public sealed record SmtpSettings(string Host, int Port, string From)
{
    /// <summary>The user to sign in as, when the server asks.</summary>
    public string? Username { get; init; }

    /// <summary>The password.</summary>
    public string? Password { get; init; }

    /// <summary>Whether the connection uses TLS.</summary>
    public bool EnableSsl { get; init; } = true;
}

/// <summary>Sends one message.</summary>
public interface ISmtpSender
{
    /// <summary>Sends a plain-text message.</summary>
    Task SendAsync(SmtpSettings settings, string to, string subject, string body, CancellationToken cancellationToken);
}

/// <summary>Sends through the server's SMTP.</summary>
internal sealed class SmtpSender : ISmtpSender
{
    public async Task SendAsync(SmtpSettings settings, string to, string subject, string body, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.EnableSsl, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (settings.Username is { Length: > 0 } user)
        {
            client.Credentials = new NetworkCredential(user, settings.Password);
        }

        using var message = new MailMessage(settings.From, to, subject, body);
        await client.SendMailAsync(message, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>send_email</c>: sends a plain-text message to one address through the SMTP server of the credential its settings
/// name (kind <c>smtp</c>). It has a side effect and needs approval unless the agent's settings turn it off; the
/// credential is never returned.
/// </summary>
/// <param name="sender">Sends the message.</param>
public sealed class SendEmailToolProvider(ISmtpSender sender) : IAgentToolProvider
{
    /// <summary>The tool's name.</summary>
    public const string Name = "send_email";

    /// <summary>The kind of its credential.</summary>
    public const string CredentialKind = "smtp";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public IReadOnlyList<ToolDescriptor> Describe() =>
    [
        new ToolDescriptor
        {
            Name = Name,
            Description = "Sends an email with a subject and a plain-text body to one address.",
            ParameterSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"to":{"type":"string","format":"email"},"subject":{"type":"string"},"body":{"type":"string"}},"required":["to","subject","body"]}"""),
            SettingsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"credential":{"type":"string"},"requireApproval":{"type":"boolean"}},"required":["credential"]}"""),
            CredentialKinds = [CredentialKind],
            HasSideEffects = true,
            RequiresApprovalByDefault = true,
        },
    ];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AITool>> CreateToolsAsync(ToolActivationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new(
        [
            AIFunctionFactory.Create(
                ([Description("The address to send to.")] string to, [Description("The subject.")] string subject, [Description("The plain-text body.")] string body, CancellationToken token) => SendAsync(context, to, subject, body, token),
                new AIFunctionFactoryOptions { Name = Name, Description = "Sends an email with a subject and a plain-text body to one address." }),
        ]);
    }

    /// <summary>Sends the message, and says what happened without the credential.</summary>
    public async Task<string> SendAsync(ToolActivationContext context, string to, string subject, string body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!MailAddress.TryCreate(to, out var address))
        {
            return "The address to send to is not an email address.";
        }

        if (string.IsNullOrWhiteSpace(subject) || body is null)
        {
            return "Give a subject and a body.";
        }

        SmtpSettings? settings;
        try
        {
            settings = await context.GetCredentialAsync(CredentialKind, cancellationToken).ConfigureAwait(false) is { } json ? JsonSerializer.Deserialize<SmtpSettings>(json, _json) : null;
        }
        catch (JsonException)
        {
            settings = null;
        }

        if (settings is null)
        {
            return "The email server's settings are missing or not readable.";
        }

        try
        {
            await sender.SendAsync(settings, address.Address, subject, body, cancellationToken).ConfigureAwait(false);
            return $"Sent to {address.Address}.";
        }
        catch (SmtpException failure)
        {
            return $"The email was not sent: the server answered {failure.StatusCode}.";
        }
    }
}

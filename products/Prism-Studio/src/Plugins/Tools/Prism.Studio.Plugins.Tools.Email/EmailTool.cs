using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Extensions;
using Prism.Studio.Plans;

namespace Prism.Studio.Plugins.Tools.Email;

/// <summary>The email tool (moved from Prism-RAG by its C3.3; re-seated by T7.5): <c>send_email</c>, a tool source.</summary>
public sealed class EmailToolPlugin : IStudioPlugin
{
    /// <inheritdoc />
    public string Id => "tools.email";

    /// <inheritdoc />
    public void Register(StudioPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton<ISmtpSender, SmtpSender>();
        builder.AddToolSource<SendEmailToolSource>();
    }
}

/// <summary>The SMTP server an email goes through, as the tool's credential holds it, as JSON.</summary>
/// <param name="Host">The server.</param>
/// <param name="Port">Its port.</param>
/// <param name="From">The sender's address.</param>
public sealed record SmtpSettings(string Host, int Port, string From)
{
    /// <summary>The account, when the server wants one.</summary>
    public string? Username { get; init; }

    /// <summary>Its password.</summary>
    public string? Password { get; init; }

    /// <summary>Whether the connection is encrypted.</summary>
    public bool EnableSsl { get; init; } = true;
}

/// <summary>Sends an email over SMTP.</summary>
public interface ISmtpSender
{
    /// <summary>Sends one email.</summary>
    Task SendAsync(SmtpSettings settings, string to, string subject, string body, CancellationToken cancellationToken);
}

/// <summary>Sends through <see cref="SmtpClient"/>.</summary>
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
        await client.SendMailAsync(message, cancellationToken);
    }
}

/// <summary><c>send_email</c>: sends one plain-text email to one address through the SMTP server the tool's credential names (its value is the
/// server's settings as JSON, read at the moment of sending). A tool with an effect: its plan should ask for approval.</summary>
/// <param name="sender">The sender.</param>
public sealed class SendEmailToolSource(ISmtpSender sender) : IToolSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string Kind => "send_email";

    /// <inheritdoc />
    public JsonElement SettingsSchema { get; } = JsonElement.Parse("""{ "type": "object" }""");

    /// <summary>Sends, or says why not.</summary>
    public async Task<string> SendAsync(ToolPlan tool, ToolActivation activation, string to, string subject, string body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(activation);
        if (!MailAddress.TryCreate(to, out _))
        {
            return "The address to send to is not an email address.";
        }

        if (string.IsNullOrWhiteSpace(subject) || body is null)
        {
            return "Give a subject and a body.";
        }

        if (tool.Credential is not { Length: > 0 } credential || activation.ReadCredential is not { } read)
        {
            return "The tool has no SMTP credential.";
        }

        SmtpSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<SmtpSettings>(await read(credential, ct), Json);
        }
        catch (JsonException)
        {
            settings = null;
        }

        if (settings is null || string.IsNullOrWhiteSpace(settings.Host) || !MailAddress.TryCreate(settings.From, out _))
        {
            return "The SMTP credential does not hold the server's host, port and sender.";
        }

        try
        {
            await sender.SendAsync(settings, to, subject, body, ct);
            return $"Sent to {to}.";
        }
        catch (SmtpException exception)
        {
            return $"The email was not sent: {exception.Message}";
        }
    }

    /// <inheritdoc />
    public ValueTask<AIFunction> CreateAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return ValueTask.FromResult(AIFunctionFactory.Create((string to, string subject, string body, CancellationToken token) => SendAsync(tool, activation, to, subject, body, token),
            tool.Descriptor.Name, tool.Descriptor.Description));
    }

    /// <inheritdoc />
    public ValueTask<ToolTestResult> TestAsync(ToolPlan tool, ToolActivation activation, CancellationToken ct) =>
        ValueTask.FromResult(new ToolTestResult(true, "The email tool sends nothing to be tested; its credential is read when it sends."));
}

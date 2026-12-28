using System.Globalization;
using Prism.Studio.Infrastructure.Localization;
using Prism.Studio.Kernel;

namespace Prism.Studio.Identity.Application;

/// <summary>
/// The emails the module sends, in each language the platform speaks (FR-ADM-013): a subject and a body per template,
/// with values put in by name, such as <c>{link}</c>. A template missing in a language is sent in English.
/// </summary>
/// <remarks>
/// An email the recipient asked for themselves (confirming an address, resetting a password) is written in the language
/// of their request; an invitation in the inviter's, since the invitee has no profile yet; and the warning that someone
/// tried to register with an address in the language of that address's account.
/// </remarks>
internal static class EmailTemplates
{
    public const string RegisterExists = "registerExists";
    public const string Confirm = "confirm";
    public const string Reset = "reset";
    public const string Invitation = "invitation";
    public const string Inbox = "inbox";

    /// <summary>The texts of the templates, by language.</summary>
    public static ResourceStrings Texts { get; } = new(typeof(EmailTemplates).Assembly, "Prism.Studio.Identity.Localization.emails");

    /// <summary>The email of a template in a culture's language, with its values put in.</summary>
    public static EmailMessage Render(string template, string to, CultureInfo culture, IReadOnlyDictionary<string, string>? values = null)
    {
        string Fill(string text) => values is null
            ? text
            : values.Aggregate(text, (filled, value) => filled.Replace("{" + value.Key + "}", value.Value, StringComparison.Ordinal));

        return new EmailMessage(to, Fill(Texts.Get(template + ".subject", culture)), Fill(Texts.Get(template + ".body", culture)));
    }

    /// <summary>The name of a workspace role in a culture's language.</summary>
    public static string RoleName(WorkspaceRole role, CultureInfo culture) => Texts.Get("role." + role.ToWireName(), culture);
}

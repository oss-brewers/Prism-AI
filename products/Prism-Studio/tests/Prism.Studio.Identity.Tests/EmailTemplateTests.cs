using System.Globalization;
using System.Text.RegularExpressions;
using Prism.Studio.Identity.Application;
using Prism.Studio.Infrastructure.Localization;
using Prism.Studio.Kernel;

namespace Prism.Studio.Identity.Tests;

/// <summary>The emails of the module in each language the platform speaks (FR-ADM-013, WP-9.11).</summary>
[Trait("Category", "Unit")]
public sealed partial class EmailTemplateTests
{
    [Fact]
    public void Every_language__has_every_template_of_English_and_no_other()
    {
        var english = EmailTemplates.Texts.KeysOf(PlatformLanguages.Source).Order(StringComparer.Ordinal).ToList();

        EmailTemplates.Texts.Languages.Should().BeEquivalentTo(PlatformLanguages.Supported);
        foreach (var language in PlatformLanguages.Supported)
        {
            EmailTemplates.Texts.KeysOf(language).Order(StringComparer.Ordinal).Should().Equal(english, "the {0} emails have the templates of the English ones", language);
        }
    }

    [Fact]
    public void Every_language__keeps_the_values_of_each_template()
    {
        foreach (var language in PlatformLanguages.Supported)
        {
            var culture = CultureInfo.GetCultureInfo(language);
            foreach (var key in EmailTemplates.Texts.KeysOf(PlatformLanguages.Source))
            {
                Placeholders(EmailTemplates.Texts.Get(key, culture)).Should().Equal(Placeholders(EmailTemplates.Texts.Get(key, CultureInfo.InvariantCulture)), "{0} in {1} has the values of English", key, language);
            }
        }
    }

    [Fact]
    public void Render__puts_the_values_into_the_template_of_the_language()
    {
        var german = EmailTemplates.Render(EmailTemplates.Invitation, "kira@example.com", CultureInfo.GetCultureInfo("de-AT"), new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["workspace"] = "Support",
            ["role"] = EmailTemplates.RoleName(WorkspaceRole.Builder, CultureInfo.GetCultureInfo("de")),
            ["days"] = "7",
            ["link"] = "https://rag.example.com/accept-invitation?token=t",
        });

        german.To.Should().Be("kira@example.com");
        german.Subject.Should().Be("Sie sind zu Support eingeladen");
        german.Body.Should().Contain("als Entwickler").And.Contain("7 Tagen").And.EndWith("https://rag.example.com/accept-invitation?token=t");
    }

    [Fact]
    public void Render__a_language_the_platform_does_not_speak__is_English()
    {
        var message = EmailTemplates.Render(EmailTemplates.Confirm, "omar@example.com", CultureInfo.GetCultureInfo("pt-BR"), new Dictionary<string, string>(StringComparer.Ordinal) { ["link"] = "https://x" });

        message.Subject.Should().Be("Confirm your email address");
    }

    private static List<string> Placeholders(string text) => [.. PlaceholderPattern().Matches(text).Select(match => match.Value).Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"\{[a-z]+\}", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PlaceholderPattern();
}

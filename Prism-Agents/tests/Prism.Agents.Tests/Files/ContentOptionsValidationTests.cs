namespace Prism.Agents.Tests.Files;

/// <summary>WP-3.9 and WP-6.4: <c>Prism:Agents:Redaction</c> and <c>Prism:Agents:Files</c> are validated with the rest of the settings, each
/// error naming its key.</summary>
[Trait("Category", "Unit")]
public sealed class ContentOptionsValidationTests
{
    [Fact]
    public void The_defaults_are_valid()
    {
        Configuration.PrismAgentsOptionsValidator.Collect(new PrismAgentsOptions()).Should().BeEmpty();
        new FilesOptions().Should().BeEquivalentTo(new { MaxFileBytes = 64L * 1024 * 1024, MaxRunBytes = 256L * 1024 * 1024, MaxTenantBytes = (long?)null });
        new RedactionOptions().AllowLossyResume.Should().BeFalse();
    }

    [Theory]
    [InlineData("MaxFileBytes")]
    [InlineData("MaxRunBytes")]
    [InlineData("MaxTenantBytes")]
    [InlineData("AllowedMediaTypes")]
    public void Each_invalid_file_setting_is_named(string setting)
    {
        var options = new PrismAgentsOptions();
        switch (setting)
        {
            case "MaxFileBytes":
                options.Files.MaxFileBytes = 0;
                break;
            case "MaxRunBytes":
                options.Files.MaxRunBytes = 10;
                break;
            case "MaxTenantBytes":
                options.Files.MaxTenantBytes = 10;
                break;
            default:
                options.Files.AllowedMediaTypes = ["text/csv", "pdf"];
                break;
        }

        Configuration.PrismAgentsOptionsValidator.Collect(options).Should().ContainSingle(e => e.Setting == $"Prism:Agents:Files:{setting}");
    }

    [Fact]
    public void An_empty_section_is_named()
    {
        var options = new PrismAgentsOptions { Files = null!, Redaction = null! };
        Configuration.PrismAgentsOptionsValidator.Collect(options).Select(e => e.Setting).Should().Contain(["Prism:Agents:Files", "Prism:Agents:Redaction"]);
    }
}

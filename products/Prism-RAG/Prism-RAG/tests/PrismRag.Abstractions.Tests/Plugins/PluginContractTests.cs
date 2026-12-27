using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Abstractions.Tests.Plugins;

public sealed class PluginManifestTests
{
    [Fact]
    public void Validate__a_complete_manifest__is_valid()
    {
        var manifest = Manifest();

        manifest.Validate().IsValid.Should().BeTrue();
        manifest.Stability.Should().Be(PluginStability.Stable);
        manifest.RequiresPlugins.Should().BeEmpty();
    }

    [Theory]
    [InlineData("search.postgres")]
    [InlineData("models.openai-compatible")]
    [InlineData("parsing.pdf.layout")]
    [InlineData("chunking.v2")]
    public void Validate__a_lower_case_dotted_id__is_accepted(string id)
    {
        (Manifest() with { Id = id }).Validate().IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("search")]
    [InlineData("Search.Postgres")]
    [InlineData("search..postgres")]
    [InlineData("search.postgres.")]
    [InlineData(".search")]
    [InlineData("1search.postgres")]
    [InlineData("search postgres")]
    [InlineData("search_postgres")]
    public void Validate__an_id_that_is_not_lower_case_and_dotted__is_reported(string id)
    {
        var outcome = (Manifest() with { Id = id }).Validate();

        outcome.Issues.Should().ContainSingle().Which.Field.Should().Be(nameof(PluginManifest.Id));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("1.0.0")]
    [InlineData("one.zero")]
    [InlineData("")]
    public void Validate__a_contract_version_that_is_not_major_minor__is_reported(string version)
    {
        var outcome = (Manifest() with { ContractVersion = version }).Validate();

        outcome.Issues.Should().ContainSingle().Which.Field.Should().Be(nameof(PluginManifest.ContractVersion));
    }

    [Fact]
    public void Validate__no_port_or_no_display_name__is_reported()
    {
        var noPorts = (Manifest() with { Implements = [] }).Validate();
        var nullPorts = (Manifest() with { Implements = null! }).Validate();
        var noName = (Manifest() with { DisplayName = " " }).Validate();

        noPorts.Issues.Should().ContainSingle().Which.Field.Should().Be(nameof(PluginManifest.Implements));
        nullPorts.Issues.Should().ContainSingle().Which.Field.Should().Be(nameof(PluginManifest.Implements));
        noName.Issues.Should().ContainSingle().Which.Field.Should().Be(nameof(PluginManifest.DisplayName));
    }

    [Fact]
    public void Validate__several_problems__are_all_reported()
    {
        var outcome = (Manifest() with { Id = "Bad", ContractVersion = "x", Implements = [] }).Validate();

        outcome.Issues.Should().HaveCount(3);
    }

    [Fact]
    public void ContractVersion__the_current_version_is_2_2()
    {
        ContractVersion.Current.Should().Be("2.2", "C3.6 removed ports, a major change, and C4.5 and C5.1 added the function and strategy ports, minor ones");
        ContractVersion.TryParse(ContractVersion.Current, out var version).Should().BeTrue();
        version.Should().Be(new Version(2, 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1")]
    [InlineData("1.2.3")]
    [InlineData("a.b")]
    [InlineData("-1.0")]
    public void ContractVersion__text_that_is_not_major_minor__does_not_parse(string? text)
    {
        ContractVersion.TryParse(text, out var version).Should().BeFalse();
        version.Should().Be(new Version(0, 0));
    }

    [Theory]
    [InlineData("1.0", "1.0", true)]
    [InlineData("1.0", "1.3", true)]
    [InlineData("1.3", "1.3", true)]
    [InlineData("1.4", "1.3", false)]
    [InlineData("2.0", "1.3", false)]
    [InlineData("1.0", "2.0", true)]
    [InlineData("1.0", "3.0", false)]
    [InlineData("junk", "1.0", false)]
    [InlineData("1.0", "junk", false)]
    public void ContractVersion__a_plugin_is_compatible_with_the_same_major_and_a_minor_the_host_has(string plugin, string host, bool expected)
    {
        ContractVersion.IsCompatible(plugin, host).Should().Be(expected);
    }

    [Fact]
    public void ContractVersion__compatibility_defaults_to_the_current_host_version()
    {
        ContractVersion.IsCompatible("1.0").Should().BeTrue();
        ContractVersion.IsCompatible("9.0").Should().BeFalse();
    }

    [Fact]
    public void PortId__knows_which_ports_one_named_provider_serves()
    {
        PortId.SearchIndex.IsInfrastructure.Should().BeTrue();
        PortId.UsageSink.IsInfrastructure.Should().BeTrue();
        PortId.Cache.IsInfrastructure.Should().BeTrue("the distributed cache is an optional infrastructure port (WP-9.6)");
        PortId.GatewayProvider.IsInfrastructure.Should().BeFalse();
        PortId.Chunker.IsInfrastructure.Should().BeFalse();
        PortId.Infrastructure.Should().HaveCount(8).And.OnlyHaveUniqueItems();
        PortId.BlobStore.ToString().Should().Be("BlobStore");
        PortId.BlobStore.Should().Be(new PortId("BlobStore"));
    }

    [Fact]
    public void PortId__every_port_has_a_name_of_its_own()
    {
        var ports = typeof(PortId).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(property => property.PropertyType == typeof(PortId))
            .Select(property => (Name: property.Name, Port: (PortId)property.GetValue(null)!))
            .ToArray();

        ports.Should().HaveCount(22, "C2.3 added the gateway provider, C3.6 removed the eight ports of PortId.Removed, C4.5 added the function port and C5.1 the strategy port");
        ports.Should().OnlyContain(entry => entry.Port.Value == entry.Name);
    }

    [Fact]
    public void PrismRagPluginAttribute__names_the_entry_point()
    {
        new PrismRagPluginAttribute(typeof(PluginManifestTests)).PluginType.Should().Be<PluginManifestTests>();
    }

    private static PluginManifest Manifest() => new()
    {
        Id = "search.postgres",
        DisplayName = "PostgreSQL search",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.SearchIndex],
    };
}

public sealed class PortExceptionTests
{
    [Fact]
    public void Hierarchy__is_as_the_design_specifies()
    {
        typeof(PortException).Should().BeAbstract().And.BeDerivedFrom<Exception>();
        typeof(TransientPortException).Should().BeDerivedFrom<PortException>();
        typeof(ThrottledPortException).Should().BeDerivedFrom<TransientPortException>();
        typeof(PermanentPortException).Should().BeDerivedFrom<PortException>();
        typeof(CapabilityNotSupportedException).Should().BeDerivedFrom<PermanentPortException>();
        typeof(PermanentPortException).Should().NotBeDerivedFrom<TransientPortException>();
    }

    [Fact]
    public void Throttled__carries_the_time_to_wait_and_the_cause()
    {
        var cause = new InvalidOperationException("429");

        var exception = new ThrottledPortException("Slow down.", TimeSpan.FromSeconds(12), cause);

        exception.RetryAfter.Should().Be(TimeSpan.FromSeconds(12));
        exception.Message.Should().Be("Slow down.");
        exception.InnerException.Should().BeSameAs(cause);
        new ThrottledPortException("Slow down.", TimeSpan.FromSeconds(1)).InnerException.Should().BeNull();
    }

    [Fact]
    public void Throttled__without_a_time_to_wait__has_none()
    {
        new ThrottledPortException().RetryAfter.Should().BeNull();
        new ThrottledPortException("Slow down.").RetryAfter.Should().BeNull();
        new ThrottledPortException("Slow down.", new InvalidOperationException()).RetryAfter.Should().BeNull();
    }

    [Fact]
    public void CapabilityNotSupported__names_the_provider_and_the_capability()
    {
        var exception = new CapabilityNotSupportedException("qdrant", "Regex");

        exception.Provider.Should().Be("qdrant");
        exception.Capability.Should().Be("Regex");
        exception.Message.Should().Be("The provider 'qdrant' does not support 'Regex'.");
    }

    [Fact]
    public void Standard_constructors__keep_the_message_and_the_cause()
    {
        var cause = new TimeoutException();
        Exception[] withCause =
        [
            new TransientPortException("m", cause),
            new PermanentPortException("m", cause),
            new CapabilityNotSupportedException("m", cause),
        ];
        Exception[] withMessage = [new TransientPortException("m"), new PermanentPortException("m"), new CapabilityNotSupportedException("m")];
        Exception[] bare = [new TransientPortException(), new PermanentPortException(), new CapabilityNotSupportedException()];

        withCause.Should().OnlyContain(exception => exception.Message == "m" && exception.InnerException == cause);
        withMessage.Should().OnlyContain(exception => exception.Message == "m" && exception.InnerException == null);
        bare.Should().OnlyContain(exception => exception is PortException);
        new CapabilityNotSupportedException("m").Provider.Should().BeNull();
    }
}

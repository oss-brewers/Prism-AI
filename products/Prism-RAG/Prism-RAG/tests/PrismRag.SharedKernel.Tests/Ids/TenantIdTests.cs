using System.Text.Json;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.SharedKernel.Tests.Ids;

/// <summary>The tenant as a string (C6.1, <c>TenantIdTests</c>; L01, section 1).</summary>
public sealed class TenantIdTests
{
    [Theory]
    [InlineData("acme")]
    [InlineData("northwind")]
    [InlineData("A.b_c-9")]
    [InlineData("0191f2a4-7c1e-7d10-9a2b-3c4d5e6f7a8b")]
    public void A_valid_identifier__is_taken_as_it_is(string text)
    {
        var tenant = new TenantId(text);

        tenant.Value.Should().Be(text);
        tenant.ToString().Should().Be(text);
        TenantId.TryParse(text, out var parsed).Should().BeTrue();
        parsed.Should().Be(tenant);
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("slash/inside")]
    [InlineData("ümlaut")]
    [InlineData("colon:inside")]
    public void An_invalid_identifier__is_refused(string text)
    {
        var act = () => new TenantId(text);

        act.Should().Throw<ArgumentException>();
        TenantId.TryParse(text, out _).Should().BeFalse();
        TenantId.IsValid(text).Should().BeFalse();
    }

    [Fact]
    public void At_most_64_characters__are_taken()
    {
        TenantId.IsValid(new string('a', 64)).Should().BeTrue();
        TenantId.IsValid(new string('a', 65)).Should().BeFalse();
    }

    [Fact]
    public void Tenants_compare_ordinally__case_matters()
    {
        new TenantId("Acme").Should().NotBe(new TenantId("acme"));
        new TenantId("acme").Should().Be(new TenantId("acme"));
        new TenantId("B").CompareTo(new TenantId("a")).Should().BeNegative("ordinal order puts upper case first");
        new TenantId("acme").GetHashCode().Should().Be(new TenantId("acme").GetHashCode());
    }

    [Fact]
    public void A_workspace_s_tenant__is_its_guid_as_uuid_text_writes_it__and_the_default_names_none()
    {
        var guid = Guid.Parse("0191F2A4-7C1E-7D10-9A2B-3C4D5E6F7A8B");

        TenantId.FromGuid(guid).Value.Should().Be("0191f2a4-7c1e-7d10-9a2b-3c4d5e6f7a8b");
        default(TenantId).IsEmpty.Should().BeTrue();
        default(TenantId).Value.Should().BeEmpty();
        TenantId.New().Value.Should().StartWith("t-").And.HaveLength(34);
    }

    [Fact]
    public void A_tenant__is_a_json_string__and_a_json_property_name()
    {
        var tenant = new TenantId("acme");

        JsonSerializer.Serialize(tenant).Should().Be("\"acme\"");
        JsonSerializer.Deserialize<TenantId>("\"northwind\"").Value.Should().Be("northwind");
        JsonSerializer.Serialize(new Dictionary<TenantId, int> { [tenant] = 1 }).Should().Be("{\"acme\":1}");
        var act = () => JsonSerializer.Deserialize<TenantId>("\"not valid\"");
        act.Should().Throw<JsonException>();
    }
}

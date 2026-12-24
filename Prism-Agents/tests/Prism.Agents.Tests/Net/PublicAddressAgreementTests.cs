using System.Net;
using CsCheck;
using Microsoft.Extensions.Options;
using Prism.Agents.Conformance.Net;
using Prism.Agents.Net;
using Prism.Agents.Security;
using Prism.Gateway.Security;

namespace Prism.Agents.Tests.Net;

/// <summary>WP-2.6: the suite has one rule for addresses (design 06, section 8; STATUS.md, section 4). <see cref="PublicAddress"/> answers as
/// Prism Gateway's <c>PublicEndpointGuard.IsPublic</c> does on every shared vector, on a sweep of every IPv4 range boundary and IPv6 prefix, and
/// on random addresses; the IPv4-mapped and NAT64 forms of a public address are refused by both; and the guard behind Prism Gateway's
/// <c>IEndpointGuard</c> answers as the gateway's reference guard does for addresses.</summary>
[Trait("Category", "Unit")]
public sealed class PublicAddressAgreementTests
{
    public static TheoryData<string> Vectors => [.. OutboundGuardVectors.Refused, .. OutboundGuardVectors.CarrierForms, .. OutboundGuardVectors.Allowed];

    [Fact]
    public void The_vector_file_has_the_counts_of_design_06_with_the_suites_rule_for_carrier_forms()
    {
        (OutboundGuardVectors.Refused.Count, OutboundGuardVectors.CarrierForms.Count, OutboundGuardVectors.Allowed.Count, OutboundGuardVectors.LoopbackSpellings.Count)
            .Should().Be((35, 2, 4, 7));
        OutboundGuardVectors.RedirectTarget.Should().Contain("{port}");
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Prism_Agents_and_Prism_Gateway_answer_alike_on_every_shared_vector(string vector)
    {
        var address = IPAddress.Parse(vector);
        PublicAddress.IsPublic(address).Should().Be(PublicEndpointGuard.IsPublic(address), vector);
        PublicAddress.IsPublic(address).Should().Be(OutboundGuardVectors.Allowed.Contains(vector), "refused and carrier forms are refused, the allowed are allowed");
    }

    [Fact]
    public void The_IPv4_mapped_and_NAT64_forms_of_a_public_address_are_refused_by_both()
    {
        foreach (var form in new[] { "::ffff:8.8.8.8", "64:ff9b::808:808", "64:ff9b:1::808:808", "::8.8.8.8", "2002:808:808::1", "2001:0:808:808::1" })
        {
            var address = IPAddress.Parse(form);
            (PublicAddress.IsPublic(address), PublicEndpointGuard.IsPublic(address)).Should().Be((false, false), form);
        }
    }

    [Fact]
    public void Both_answer_alike_on_every_IPv4_range_boundary()
    {
        byte[] seconds = [0, 1, 15, 16, 31, 32, 51, 63, 64, 88, 99, 127, 128, 167, 168, 169, 253, 254, 255];
        byte[] thirds = [0, 1, 2, 99, 100, 113, 255];
        for (var first = 0; first <= 255; first++)
        {
            foreach (var second in seconds)
            {
                foreach (var third in thirds)
                {
                    var address = new IPAddress([(byte)first, second, third, 1]);
                    PublicAddress.IsPublic(address).Should().Be(PublicEndpointGuard.IsPublic(address), address.ToString());
                }
            }
        }
    }

    [Fact]
    public void Both_answer_alike_on_every_IPv6_prefix()
    {
        for (var high = 0; high <= 0xFFFF; high += 0x11)
        {
            foreach (var second in new ushort[] { 0, 1, 0x0db8, 0x0064, 0xff9b, 0x1ff, 0x200 })
            {
                var bytes = new byte[16];
                (bytes[0], bytes[1], bytes[2], bytes[3], bytes[15]) = ((byte)(high >> 8), (byte)high, (byte)(second >> 8), (byte)second, 1);
                var address = new IPAddress(bytes);
                PublicAddress.IsPublic(address).Should().Be(PublicEndpointGuard.IsPublic(address), address.ToString());
            }
        }
    }

    [Fact]
    public void Both_answer_alike_on_random_addresses()
    {
        Gen.Byte.Array[4].Sample(bytes => PublicAddress.IsPublic(new IPAddress(bytes)) == PublicEndpointGuard.IsPublic(new IPAddress(bytes)), iter: 20_000);
        Gen.Byte.Array[16].Sample(bytes => PublicAddress.IsPublic(new IPAddress(bytes)) == PublicEndpointGuard.IsPublic(new IPAddress(bytes)), iter: 20_000);
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void The_guard_behind_IEndpointGuard_answers_as_the_gateways_reference_guard_for_addresses(string vector)
    {
        var address = IPAddress.Parse(vector);
        var endpoint = new Uri("https://models.example.org/");
        var ours = new OutboundEndpointGuard(Options.Create(new PrismAgentsOptions())).CheckAddress("tenant", endpoint, address);
        var reference = new PublicEndpointGuard().CheckAddress("tenant", endpoint, address);
        ours.Allowed.Should().Be(reference.Allowed, vector);
    }

    [Fact]
    public async Task The_guard_behind_IEndpointGuard_refuses_endpoints_as_the_outbound_guard_does_and_honours_the_allow_list()
    {
        var options = new PrismAgentsOptions();
        options.Http.Outbound.AllowedHosts.Add("ollama.internal");
        var guard = new OutboundEndpointGuard(Options.Create(options));
        var ct = TestContext.Current.CancellationToken;
        (await guard.CheckEndpointAsync("t", new Uri("https://models.example.org/v1"), ct)).Allowed.Should().BeTrue();
        (await guard.CheckEndpointAsync("t", new Uri("http://models.example.org/v1"), ct)).Allowed.Should().BeFalse("TLS is required");
        (await guard.CheckEndpointAsync("t", new Uri("https://k:s@models.example.org/"), ct)).Allowed.Should().BeFalse("credentials in an address");
        (await guard.CheckEndpointAsync("t", new Uri("https://169.254.169.254/"), ct)).Allowed.Should().BeFalse("a literal address is checked at once");
        (await guard.CheckEndpointAsync("t", new Uri("https://[::ffff:8.8.8.8]/"), ct)).Allowed.Should().BeFalse("a carrier form");
        (await guard.CheckEndpointAsync("t", new Uri("https://8.8.8.8/"), ct)).Allowed.Should().BeTrue();
        guard.CheckAddress("t", new Uri("https://ollama.internal/"), IPAddress.Parse("10.0.0.7")).Allowed.Should().BeTrue("an allowed host may be private");
        guard.CheckAddress("t", new Uri("https://other.internal/"), IPAddress.Parse("10.0.0.7")).Reason.Should().Contain("not public");
    }
}

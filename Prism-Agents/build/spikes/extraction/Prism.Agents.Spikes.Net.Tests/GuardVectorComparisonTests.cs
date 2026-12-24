using System.Net;
using Prism.Agents.Spikes.Net;
using Prism.Gateway.Security;

// The spike's own case, not a parity case (WP-0.8): design 06 section 8 holds the three products to the same refusal rules and the same
// vectors. This runs Prism-RAG's vectors (SsrfFixtureTests) through the lifted guard and through Prism Gateway's reference guard,
// PublicEndpointGuard, which Prism-Agents' host would register behind the gateway's IEndpointGuard, and names where they disagree.
namespace Prism.Agents.Spikes.Net.Tests;

[Trait("Category", "Unit")]
public sealed class GuardVectorComparisonTests
{
    [Fact]
    public void The_lifted_guard_and_Prism_Gateways_reference_guard__differ_on_two_vectors__public_IPv4_in_mapped_and_NAT64_form()
    {
        var gateway = new PublicEndpointGuard();
        var endpoint = new Uri("https://example.org/");
        var vectors = SsrfFixtureTests.Private.Select(row => (string)row.Data).Concat(SsrfFixtureTests.Public.Select(row => (string)row.Data));

        var differences = vectors
            .Select(text => IPAddress.Parse(text))
            .Select(address => (Address: address.ToString(), Lifted: !SsrfGuard.IsPrivate(address), Gateway: gateway.CheckAddress("tenant", endpoint, address).Allowed))
            .Where(verdict => verdict.Lifted != verdict.Gateway)
            .Select(verdict => $"{verdict.Address}: lifted {(verdict.Lifted ? "allows" : "refuses")}, gateway {(verdict.Gateway ? "allows" : "refuses")}")
            .ToList();

        // Two of Prism-RAG's 41 vectors: a public IPv4 address in its IPv4-mapped and in its NAT64 IPv6 form, which Prism-RAG judges by the
        // IPv4 address they carry and Prism Gateway refuses as forms that carry one. Every private vector is refused by both. WP-2.6 settles the
        // suite's rule (extraction-record.md).
        differences.Should().Equal("::ffff:8.8.8.8: lifted allows, gateway refuses", "64:ff9b::808:808: lifted allows, gateway refuses");
    }
}

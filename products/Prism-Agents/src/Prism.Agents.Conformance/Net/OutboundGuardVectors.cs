using System.Text.Json;

namespace Prism.Agents.Conformance.Net;

/// <summary>The outbound guard's shared test vectors, <c>outbound-guard-vectors.json</c> (design 06, section 8): the addresses every guard of
/// the suite refuses, the IPv6 forms that carry a public IPv4 address, which it also refuses, the public addresses it allows, the spellings of
/// loopback, and the target of the redirect to a private address. <c>TCK-GUARD</c> runs them; the file is what the suite's products share.</summary>
public static class OutboundGuardVectors
{
    private static readonly Lazy<JsonDocument> File = new(() =>
    {
        using var stream = typeof(OutboundGuardVectors).Assembly.GetManifestResourceStream("Prism.Agents.Conformance.Net.outbound-guard-vectors.json")
            ?? throw new InvalidOperationException("The vectors are not embedded in the conformance package.");
        return JsonDocument.Parse(stream);
    });

    /// <summary>The addresses that are refused: loopback, private, shared, link-local and metadata, reserved, multicast and broadcast, in their
    /// IPv4, IPv6, IPv4-mapped, IPv4-compatible and NAT64 forms; 35 of them.</summary>
    public static IReadOnlyList<string> Refused => Strings("refused");

    /// <summary>A public IPv4 address in its IPv4-mapped and in its NAT64 form, which the suite refuses as forms that carry an address.</summary>
    public static IReadOnlyList<string> CarrierForms => Strings("carrierForms");

    /// <summary>Public addresses, which are allowed.</summary>
    public static IReadOnlyList<string> Allowed => Strings("allowed");

    /// <summary>Seven spellings of the loopback address in a URL's host: decimal, hexadecimal, short, a name, IPv6 and IPv4-mapped.</summary>
    public static IReadOnlyList<string> LoopbackSpellings => Strings("loopbackSpellings");

    /// <summary>The target of the redirect to a private address, with <c>{port}</c> for the port of the server behind it.</summary>
    public static string RedirectTarget => File.Value.RootElement.GetProperty("redirectTarget").GetString()!;

    private static string[] Strings(string name) => [.. File.Value.RootElement.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Prism.Agents.Sandbox;

/// <summary>A network destination that a sandbox may reach: a host and a port (design 10, section 5; SBX-5). The host is compared without
/// regard to case, as a DNS name is.</summary>
public sealed record SandboxDestination
{
    /// <summary>Creates a destination.</summary>
    /// <param name="host">The host's name or address.</param>
    /// <param name="port">The port, from 1 to 65535.</param>
    public SandboxDestination(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        if (host.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '@'))
        {
            throw new ArgumentException($"The host '{host}' is not a host name or an address.", nameof(host));
        }

        Host = host.ToLowerInvariant();
        Port = port;
    }

    /// <summary>The host, in lower case.</summary>
    public string Host { get; }

    /// <summary>The port.</summary>
    public int Port { get; }

    /// <summary>Parses <c>host:port</c>, as configuration writes a destination; an IPv6 address is written in brackets, <c>[::1]:443</c>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="destination">The destination, when the text is valid.</param>
    /// <returns>Whether the text is valid.</returns>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out SandboxDestination? destination)
    {
        destination = null;
        var colon = text?.LastIndexOf(':') ?? -1;
        if (text is null || colon <= 0 || !int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            return false;
        }

        var host = text[..colon];
        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            host = host[1..^1];
        }

        try
        {
            destination = new SandboxDestination(host, port);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public override string ToString() => Host.Contains(':', StringComparison.Ordinal) ? $"[{Host}]:{Port}" : $"{Host}:{Port}";
}

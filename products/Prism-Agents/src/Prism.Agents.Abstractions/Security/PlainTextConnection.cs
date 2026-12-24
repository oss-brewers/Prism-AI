namespace Prism.Agents.Security;

/// <summary>A connection that a setting lets use plain text, without TLS (design 09, section 11; NFR-SEC-1), which the host's start-up log names.</summary>
/// <param name="Connection">What the connection is, such as <c>the remote sandbox executor</c>.</param>
/// <param name="Address">Where it goes, without credentials, such as <c>http://executor.internal:8080</c>.</param>
/// <param name="Setting">The setting that allows it, such as <c>Prism:Agents:Sandbox:Remote:AllowPlainHttp</c>.</param>
public sealed record PlainTextConnection(string Connection, string Address, string Setting);

/// <summary>Says which connections of a package its settings let use plain text, so that the host's start-up check names each in its log
/// (design 09, section 11; NFR-SEC-1). A package registers one with <c>TryAddEnumerable</c>; the check reads them all when the host starts.</summary>
public interface IPlainTextConnectionSource
{
    /// <summary>The connections that will use plain text; empty when none does.</summary>
    /// <returns>The connections.</returns>
    IEnumerable<PlainTextConnection> PlainTextConnections();
}

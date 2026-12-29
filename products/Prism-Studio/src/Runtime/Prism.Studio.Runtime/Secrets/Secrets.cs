using System.Collections.Concurrent;
using Prism.Gateway.Hosting;
using IRedactor = Prism.Agents.Security.IRedactor;
using RedactionContext = Prism.Agents.Security.RedactionContext;

namespace Prism.Studio.Runtime.Secrets;

/// <summary>Reads a workspace's secret by name, at the moment of use (T2.3; STU-SEC-3).</summary>
public interface ISecretReader
{
    /// <summary>The secret's value.</summary>
    ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct);
}

/// <summary>Reads secrets through the host's secret provider (Prism Gateway's <see cref="ISecretProvider"/>), under the name
/// <c>studio/&lt;workspace&gt;/&lt;name&gt;</c> in the workspace's scope, and tells the redactor each value it resolved.</summary>
public sealed class SecretReader(ISecretProvider provider, ResolvedSecrets resolved) : ISecretReader
{
    /// <summary>The provider's name of a workspace's secret.</summary>
    public static string ReferenceOf(WorkspaceId workspace, string name) => $"studio/{workspace.Value}/{name}";

    /// <inheritdoc />
    public async ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var secret = await provider.GetAsync(new SecretReference(ReferenceOf(workspace, name)), workspace.Value, ct);
        var value = secret.Reveal();
        resolved.Add(name, value);
        return value;
    }
}

/// <summary>The reader of a host without a secret provider: every read is refused, so that a tool with a credential fails visibly.</summary>
public sealed class MissingSecretReader : ISecretReader
{
    /// <inheritdoc />
    public ValueTask<string> ReadAsync(WorkspaceId workspace, string name, CancellationToken ct) =>
        throw new Prism.Agents.Tools.ToolException("The tool's credential cannot be read: the host has no secret provider.", "secret.unavailable");
}

/// <summary>The secret values this process has resolved, which no log, event or stored content may carry.</summary>
public sealed class ResolvedSecrets
{
    /// <summary>Values shorter than this are not tracked: they would redact ordinary words.</summary>
    public const int MinimumLength = 6;

    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>Records a value under its secret's name.</summary>
    public void Add(string name, string value)
    {
        if (value is { Length: >= MinimumLength })
        {
            _values[value] = name;
        }
    }

    /// <summary>The text with each resolved value replaced by <c>[secret:&lt;name&gt;]</c>.</summary>
    public string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var (value, name) in _values)
        {
            if (text.Contains(value, StringComparison.Ordinal))
            {
                text = text.Replace(value, $"[secret:{name}]", StringComparison.Ordinal);
            }
        }

        return text;
    }
}

/// <summary>Prism-Agents' redactor with the resolved secrets taken out first, then the host's own redactor where it has one (SEC-8).</summary>
public sealed class StudioSecretRedactor(ResolvedSecrets secrets, IRedactor? inner = null) : IRedactor
{
    /// <inheritdoc />
    public string Redact(string text, RedactionContext context)
    {
        var redacted = secrets.Redact(text);
        return inner is null ? redacted : inner.Redact(redacted, context);
    }
}

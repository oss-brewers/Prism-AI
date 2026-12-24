using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The parent reference of an agent node's run (design 08, section 7): the workflow instance, the node and the activation's ordinal.
/// The run's idempotency key is <c>workflow:&lt;instance&gt;/&lt;node&gt;/&lt;ordinal&gt;</c>, which the run record keeps, so that the run names
/// its workflow for tracing and audit and a repeated activation returns the run it started; its identifier is derived from the same three, so
/// that it is the same on every process.</summary>
/// <param name="Instance">The workflow instance.</param>
/// <param name="Node">The node's name.</param>
/// <param name="Ordinal">The activation's ordinal within the instance.</param>
internal sealed record AgentNodeLineage(string Instance, string Node, int Ordinal)
{
    public const string KeyPrefix = "workflow:";

    /// <summary>The prefix of the identifier of every run an agent node starts.</summary>
    public const string RunPrefix = "wf-";

    /// <summary>The run's idempotency key.</summary>
    public string Key => string.Create(CultureInfo.InvariantCulture, $"{KeyPrefix}{Instance}/{Node}/{Ordinal}");

    /// <summary>The run's identifier: <c>wf-</c> and 32 hexadecimal digits of the SHA-256 of the key.</summary>
    public RunId RunId => new(RunPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Key)))[..32]);

    /// <summary>The lineage a run's idempotency key names, or null for a run that no agent node started.</summary>
    public static AgentNodeLineage? Parse(string? key)
    {
        if (key is null || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = key[KeyPrefix.Length..];
        var last = rest.LastIndexOf('/');
        var first = last > 0 ? rest.LastIndexOf('/', last - 1) : -1;
        if (first <= 0 || !int.TryParse(rest[(last + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal))
        {
            return null;
        }

        var node = rest[(first + 1)..last];
        return node.Length == 0 ? null : new AgentNodeLineage(rest[..first], node, ordinal);
    }

    /// <summary>Refuses a node name that is empty or holds anything but letters, digits, <c>.</c>, <c>_</c> and <c>-</c>.</summary>
    public static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.Length > 100 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ArgumentException($"'{name}' is not a node name: up to 100 letters, digits, '.', '_' and '-'.", nameof(name));
        }
    }
}

using System.Text;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Security;

/// <summary>Where a value of content belongs: the associated data of its ciphertext (design 02, section 9). A value copied to another tenant,
/// table, column or row does not decrypt.</summary>
/// <param name="Tenant">The tenant that owns the row.</param>
/// <param name="Table">The table, such as <c>run_tool_calls</c>.</param>
/// <param name="Column">The column the value is read from, such as <c>arguments</c>.</param>
/// <param name="Key">The row's key within the tenant, such as <c>run/step/call</c>.</param>
public readonly record struct ContentBinding(TenantId Tenant, string Table, string Column, string Key)
{
    /// <summary>The associated data: the four parts in UTF-8, separated by U+001F.</summary>
    /// <returns>The bytes.</returns>
    public byte[] ToAssociatedData() => Encoding.UTF8.GetBytes($"{Tenant.Value}\u001F{Table}\u001F{Column}\u001F{Key}");
}

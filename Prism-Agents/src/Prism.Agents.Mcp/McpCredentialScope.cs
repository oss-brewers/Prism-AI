namespace Prism.Agents.Mcp;

/// <summary>Where the secret references of an MCP server's headers are resolved (design 09, section 7; SEC-4, TEN-7).</summary>
public enum McpCredentialScope
{
    /// <summary>In the scope of the tenant whose run connects, so that each tenant's connection carries that tenant's credentials and no
    /// other's. The default.</summary>
    Tenant = 0,

    /// <summary>In the deployment's configuration: one credential of the operator's, sent by every tenant's connection, each still its own.</summary>
    Deployment = 1,
}

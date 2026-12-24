# Agents in other processes (A2A preview)

> **Preview.** `PrismAI.Agents.Protocols.A2A` is a preview package, versioned on its own (`0.1.0-preview.1`) and not part of version 1.0.
> Its API may change in any release. It is built and tested apart from the 1.0 packages.

The Agent-to-Agent protocol (A2A) lets an agent in one process call an agent in another, possibly of another organisation and another
framework. The package does both sides: it **serves** a governed agent over A2A, and it **calls** a remote A2A agent as a tool.

## Serving an agent

A served agent is reached over the protocol's JSON-RPC binding (`MapA2AJsonRpc`) or its HTTP+JSON binding (`MapA2AHttpJson`), with its
agent card, on your ASP.NET Core application and behind your own authentication:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/A2A.cs#serve -->
```csharp
// POST /a2a/support (JSON-RPC) and /a2a/support/.well-known/agent-card.json, behind your own authentication.
app.MapA2AJsonRpc("support", "/a2a/support", o =>
{
    o.Description = "Answers customers about their orders.";
    o.MaxWait = TimeSpan.FromSeconds(30);
}).RequireAuthorization();
```

Each message is a run like any other: the caller's tenant is resolved from the credential, the permission `runs.start` is checked, and the
run has the agent's tools, approvals, guardrails, limits and audit. A message waits for its run up to `MaxWait` (two minutes by default); a
run that has not ended by then — one that waits for an approval, say — is answered as a task that is still working, whose id is the run's,
and the caller reads it later. A message is at most `MaxInputLength` characters (32,768 by default).

## Calling a remote agent

A remote agent is a tool of a local agent. Its registration names its address, its risk and the secrets of its credentials:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/A2A.cs#call-source -->
```csharp
// Gives the agent "planner" a remote agent as the tool "remote_pricing".
internal sealed class PlannerSource(IServiceProvider services) : IAgentDefinitionSource
{
    private static readonly A2AAgentRegistration Pricing = new()
    {
        Name = "remote_pricing",
        Url = new Uri("https://pricing.example.com/a2a/pricing"),
        Headers = new Dictionary<string, string> { ["Authorization"] = "pricing-a2a-token" },
        Risk = ToolRisk.ReadOnly,
        Timeout = TimeSpan.FromMinutes(1),
        MaxCostPerCall = 0.10m,
    };

    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        if (name != "planner")
        {
            return null;
        }

        var remote = await A2AAgentToolProvider.CreateAsync(Pricing, services, tenant, ct);
        return new AgentBuilder("planner")
            .WithInstructions("You plan orders. Ask remote_pricing for prices.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTools(remote)
            .Build();
    }
}
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/A2A.cs#call-register -->
```csharp
services.AddSingleton<IAgentDefinitionSource, PlannerSource>();
```

| Field | Meaning |
|---|---|
| `Name` | The tool's name, as the model sees it |
| `Url`, `Binding`, `CardUrl` | The remote agent's address, its binding (JSON-RPC by default), and its card (`{Url}/.well-known/agent-card.json` by default). The outbound guard checks the address at every connection |
| `Headers` | Each value is the **name of a secret**, fetched through your secret provider for each call, in the calling run's tenant's scope by default. Never a value |
| `Risk` | Required. What a remote agent does is not known here: class a call that may change something accordingly, and approval rules follow |
| `Timeout` | Two minutes by default, at most ten; counted in the calling run's active time |
| `MaxCostPerCall` | What one call may cost; a call is refused when the run's budget has less left |
| `MaxResultBytes` | 64 KiB of the answer reach the model |

The remote agent's card is treated as data: its description comes from the remote party, so review it as untrusted text.

## See also

- [Multi-agent work](multi-agent.md): agents in the same process.
- [Tools](tools.md): the pipeline every call goes through.

# Tools

A tool is something the model may ask to call. Prism-Agents runs every tool the same way, whatever it is: the call's arguments are checked
against the tool's schema, the deployment's and the tenant's tool policy is applied, guardrails and hooks run, an approval is asked for if a
rule says so, the call runs with a time limit and its retry policy, its result is cut to a size, and the call is journalled and audited. A
tool can be:

- a method of your application ([host functions](#host-functions));
- a built-in tool of `PrismAI.Agents.Tools` ([built-in tools](#built-in-tools));
- a tool of an MCP server ([MCP servers](#mcp-servers));
- a tool the model's provider runs itself ([hosted tools](#hosted-tools));
- code run in a sandbox ([code execution](code-execution.md)), a question to the user ([approvals and questions](approvals-and-questions.md#questions)),
  or another agent ([multi-agent work](multi-agent.md)).

## Host functions

A tool is a method. Its description and its parameters' descriptions are what the model reads, so write them for the model:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#host-function -->
```csharp
[Description("Refunds an order, in full or in part.")]
public static string RefundOrder(
    [Description("The order number.")] string order,
    [Description("The amount to refund.")] decimal amount,
    ToolContext context)
{
    // The model never sees or fills the context: the runtime passes it.
    context.Logger.LogInformation("Run {Run} refunds order {Order}.", context.Run, order);
    if (amount <= 0)
    {
        // The model reads this message as the call's result, and can try again.
        throw new ToolException("The amount must be more than zero.");
    }

    return $"Refunded {amount:0.00} on order {order} for {context.User?.Id.ToString() ?? "an anonymous user"}.";
}
```

- A parameter of type `ToolContext` is filled by the runtime, never by the model: it carries the tenant, the user, the session, the run, the agent, the
  step, the call's id and attempt, a logger, your services and the call's cancellation. A `CancellationToken` parameter is filled the same way.
- A `ToolException` is a failure the model is told about: its message becomes the call's result, and the model can try again. Any other
  exception is reported to the model as `tool.failed` with an error id and without its message, which is logged under that id.
- The call's id is the same on every attempt and after a crash, so a tool that changes state can use it as an idempotency key.

Add the tool to an agent with its risk, and settings of its own if the defaults do not suit it:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#add-tools -->
```csharp
agents.AddAgent("support", agent => agent
    .WithInstructions("You help customers with their orders.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddTool(ToolFunctions.Create(OrderStatus, "order_status"), ToolRisk.ReadOnly)
    .AddTool(ToolFunctions.Create(RefundOrder, "refund_order"), ToolRisk.StateChanging, tool =>
    {
        tool.Timeout = TimeSpan.FromSeconds(20);
        tool.ErrorsEndRun = false;
        tool.MaxResultBytes = 16 * 1024;
    }));
```

| Setting | Default |
|---|---|
| `Timeout` | 60 seconds (`Prism:Agents:Tools:DefaultTimeout`) |
| `Retry` | By the risk: three attempts for `ReadOnly`, none for the others |
| `ErrorsEndRun` | `false`: a failure is told to the model, which may carry on |
| `MaxResultBytes`, `OnOverflow` | 64 KiB; a larger result is cut (`ResultOverflow.Truncate`) |
| `ParallelSafe` | By the risk: `ReadOnly` calls run beside each other |

### Risk

Every tool must declare its risk: `ReadOnly`, `StateChanging` or `Destructive`. There is no default; a tool without one is refused with
`tool.risk_missing` when the application starts. The risk decides retries and parallel calls, and approval rules can select calls by it
([approvals and questions](approvals-and-questions.md)). The deployment can refuse every tool above a risk (`Prism:Agents:Tools:MaxRisk`) or
outside a list (`Prism:Agents:Tools:Allowed`), and a tenant's settings can narrow that further; a refused call is reported to the model as
`policy.not_permitted` and audited as `tool.denied`.

## Built-in tools

`PrismAI.Agents.Tools` has four tools, none on until you add it:

| Tool | Risk | Does |
|---|---|---|
| `http_fetch` | `ReadOnly` | Fetches a URL from a list of hosts you give, through the outbound guard: no private, loopback or metadata address, whatever the model asks. Reads at most 1 MiB, of text, JSON or XML, in 30 seconds |
| `file_read` | `ReadOnly` | Reads a file of the run or its session from the file store |
| `file_write` | `StateChanging` | Writes a file of the run |
| `file_list` | `ReadOnly` | Lists the run's and the session's files |

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#built-in -->
```csharp
var builtIn = BuiltInTools.Create(t => t
    .AddHttpFetch(o => o.AllowedHosts.Add("docs.example.com"))
    .AddFileTools());

agents.AddAgent("researcher", agent => agent
    .WithInstructions("You answer from the product documentation at docs.example.com.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .AddTools(builtIn, BuiltInTools.HttpFetch, BuiltInTools.FileRead));
```

`AddBuiltInTools` on the `AddPrismAgents` builder makes chosen built-in tools available by name to every agent, for example to
[agents defined in configuration](defining-agents.md#agents-in-configuration). The file tools are described in [files](files.md).

## Hosted tools

Some model providers run tools themselves: a code interpreter, a web search, a connection to an MCP server. Such a tool runs at the provider,
outside Prism-Agents' tool pipeline, sandbox, outbound guard and approvals. That is why it is offered only when three parties agree:

1. the agent enables it;
2. the deployment permits its kind in `Prism:Agents:Tools:HostedTools`, which is **empty by default**;
3. the tenant's tool policy permits its kind too, which is also empty by default.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#hosted -->
```csharp
agents.AddAgent("analyst", agent => agent
    .WithInstructions("You look things up on the web when you need to.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .EnableHostedTool(new HostedWebSearchTool()));
```

```json
{ "Prism": { "Agents": { "Tools": { "HostedTools": [ "WebSearch" ] } } } }
```

A tenant's administrator cannot permit a kind the deployment does not: the write is refused with `settings.exceeds_deployment`. If your
application used hosted tools before version 1.0, set `Prism:Agents:Tools:HostedTools`, or they are no longer offered
([changes that need your action](../operations/release-notes-actions.md)). The model must also support the tool (`model.capability_missing`
otherwise).

## MCP servers

`PrismAI.Agents.Mcp` offers the tools of Model Context Protocol servers to an agent, as tools like any other: through the same pipeline, with a
risk for each, approvals, the outbound guard on every connection, and credentials from your secret provider. Connections are held per tenant
and closed when idle.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#mcp-register -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddMcpTools(builder.Configuration);
builder.Services.AddSingleton<IAgentDefinitionSource, OrdersAgentSource>();
```

A server's registration says how to reach it and how to treat its tools. Because the tools of a server are known only once it is
reached, the agent is built by a definition source when it is looked up:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#mcp-source -->
```csharp
// Builds the agent "orders" with the tools of the MCP server "orders" when the agent is looked up.
internal sealed class OrdersAgentSource(McpConnectionPool pool) : IAgentDefinitionSource
{
    private static readonly McpServerRegistration Orders = new()
    {
        Name = "orders",
        Transport = McpTransportKind.StreamableHttp,
        Url = new Uri("https://mcp.example.com/orders"),
        Headers = new Dictionary<string, string> { ["Authorization"] = "orders-mcp-token" },
        DefaultRisk = ToolRisk.ReadOnly,
        Tools = new Dictionary<string, McpToolSettings>
        {
            ["cancel_order"] = new(Risk: ToolRisk.Destructive, Timeout: TimeSpan.FromSeconds(30)),
        },
        PinnedToolsHash = "sha256:<the hash you reviewed>",
    };

    public async ValueTask<AgentDefinition?> FindAsync(string name, string? version, TenantId tenant, CancellationToken ct)
    {
        if (name != "orders")
        {
            return null;
        }

        var tools = await McpToolProvider.CreateAsync(Orders, pool, tenant, ct);
        return new AgentBuilder("orders")
            .WithInstructions("You look up and change orders with the orders tools.")
            .UseModel("anthropic/claude-sonnet-5-5")
            .AddTools(tools)
            .Build();
    }
}
```

| Field | Meaning |
|---|---|
| `Name` | The server's name. Its tools are offered as `<name>__<tool>`, so two servers' tools cannot collide |
| `Transport`, `Url` | Streamable HTTP and its address, checked by the outbound guard when registered and at every connection |
| `Transport`, `Command`, `Arguments` | Or a local process (stdio), only if the deployment sets `Prism:Agents:Mcp:AllowStdio` and lists the command in `Prism:Agents:Mcp:StdioCommands`. The process inherits nothing of your environment beyond what `Environment` names |
| `Headers`, `Environment` | Each value is the **name of a secret**, fetched through your secret provider when a connection is made, in the tenant's scope by default (`CredentialScope`). Never a value |
| `DefaultRisk`, `Tools` | The risk of a tool its settings do not classify (required), and settings per tool: risk, timeout |
| `AllowedTools` | The tools that may be offered; all when empty |
| `PinnedToolsHash` | The pin of the tool list you reviewed ([pins](#pins)) |
| `AllowPlainHttp` | Lets this server alone be reached over plain `http` where the deployment requires TLS: only at its own host, never after a redirect from https. The start-up log names every server that uses it. Off by default |

A tool's description comes from the server, so treat it as untrusted text: the model is shown at most
`Prism:Agents:Mcp:MaxDescriptionLength` characters of it (1,024 by default), and you review it before you pin the list. A tenant can register servers of its own in its settings, but only at hosts the operator lists in
`Prism:Agents:Tools:McpServerHosts`.

### Pins

A server can change its tools at any time, and a changed description is a way to steer a model. A **pin** is the hash of the tool list you
reviewed. When the server lists anything else, its tools are withheld until you review the new list and renew the pin:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Tools.cs#mcp-pin -->
```csharp
// The hash of the list the server gives now: review the tools, then store it as PinnedToolsHash.
string pin = tools.ToolsHash;
bool withheld = tools.Withheld; // true when the list differs from the stored pin
```

The pin covers each tool's name, description, input schema, title and annotations (the title and the read-only, destructive, idempotent
and open-world hints, with an absent hint told apart from a false one). **Version 1.0 added the title and the annotations to the pin**, so
every pin stored before it differs and must be renewed: the tools of a pinned server are withheld until you do
([changes that need your action](../operations/release-notes-actions.md)).

The MCP settings of the deployment, such as the idle time, the refresh of tool lists and the connections per tenant, are under
`Prism:Agents:Mcp` ([the configuration reference](../operations/configuration.md)).

## See also

- [Guardrails and hooks](guardrails-and-hooks.md): checks on tool calls.
- [Approvals and questions](approvals-and-questions.md): calls that wait for a person.
- [The outbound guard and other protections](../security/README.md).

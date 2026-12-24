# Health checks

Prism-Agents contributes .NET health checks for the stores, the run host and each optional service a deployment uses. A host maps them to
two endpoints: `/health/live`, which says the process is running, and `/health/ready`, which says it can serve, reflecting required
dependencies only. An orchestrator restarts a process that is not live and takes a process that is not ready out of the load balancer.

## The checks

| Check | Tag | Reports |
|---|---|---|
| `prism-agents-live` | `live` | Healthy while the process runs; it depends on nothing |
| `prism-agents-stores` | `ready` | Unhealthy when the database does not answer a bounded query within the time limit, or its schema's version is one this build does not support |
| `prism-agents-run-host` | `ready` | Unhealthy when the run host's stores cannot be reached, or the dispatcher of a worker is not running |
| `prism-agents-tenant-deletions` | `ready` | Degraded, never unhealthy, when the last retention pass of this process found a tenant deletion past its deadline ([retention and deletion](../security/retention-and-deletion.md#deleting-a-tenant)) |
| `prism-agents-sandbox` | `optional` | Degraded when the container engine or the executor cannot be reached, or the probed isolation level is below the minimum. Code tools are then unavailable, and nothing else is |
| `prism-agents-mcp` | `optional` | Degraded while the last connection to an MCP server failed, naming the server and never its address |

An optional check is never worse than degraded, so one provider's outage never takes an instance out of rotation. Every check has a time
limit (two seconds unless the host gives another); a check that fails or is late reports its kind, never an exception's message.

Prism Gateway's checks of its store and model connections are the gateway's own (`AddPrismGatewayStore`, `AddPrismGatewayConnection`); add
them beside these. The sandbox executor service has its own endpoints, `/healthz/live` and `/healthz/ready` ([sandbox setup](sandbox-setup.md)).

## With the server package

`AddPrismAgentsServer()` adds the checks, and `MapPrismAgents` maps `/health/live` and `/health/ready` at the root of the application, open
to every caller, as [deployment](deployment.md#the-server-package) shows. `PrismAgentsServerOptions.MapHealthChecks` turns that off for a
host that maps them itself.

## Without the server package

Add the checks to the host's health checks and map the endpoints by tag:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#health -->
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddPrismAgents(builder.Configuration);
builder.Services.AddHealthChecks().AddPrismAgentsHealthChecks(timeout: TimeSpan.FromSeconds(2));

var app = builder.Build();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains(PrismAgentsHealthTags.Live) });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains(PrismAgentsHealthTags.Ready) });
```

To see the optional checks too, map a third endpoint for an operator's dashboard, with `PrismAgentsHealthTags.Optional` in the predicate,
and alert on it ([the runbook](runbook.md#a-health-check-is-degraded)).

## A check of your own

A component that reaches a service of its own adds an `IComponentHealthCheck`; `AddPrismAgentsHealthChecks` adds it with the same time
limit and the tag its `Required` property gives. See [extension points](../extending/README.md#health-checks).

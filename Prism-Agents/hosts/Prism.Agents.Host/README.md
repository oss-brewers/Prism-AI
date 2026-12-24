# The reference host of Prism-Agents

`Prism.Agents.Host` is a runnable ASP.NET Core application that composes the packages of Prism-Agents as a deployment does. [deploy/](../../deploy/README.md) runs it as a container image ([images/host](../../images/host/README.md)). It is not a package: Prism-Agents is a set of libraries inside a host, and this is one such host, kept as a reference and as the image of the Docker Compose deployment. A deployment with tools of its own builds its own host the same way.

## What it composes

| Part | How |
|---|---|
| The runtime | `AddPrismAgents(configuration)`, then `PrismAgentsHostComposition` |
| Model access | Prism Gateway in process (decision D14): `AddPrismGateway` with the Anthropic and OpenAI providers and endpoints that speak OpenAI's protocol (`"Provider": "openai-compatible"`). Connections come from `Prism:Gateway:Connections`, keys from `Prism:Gateway:Secrets:<name>` |
| Stores | The PostgreSQL stores over `Prism:Agents:Stores:PostgreSql:ConnectionString` (the runtime role) and `ManagementConnectionString` (the management role, for the reads across tenants; finding R-25). Verified TLS is required |
| Run host | Prism AI Workflow on PostgreSQL (its stores and messaging) over the runtime role's connection. `prism-agents migrate` migrates its schema, `prism_workflow`, after `prism_agents` |
| Agents | The tools of `ExampleTools.cs`, registered by name, and every agent declared under `Prism:Agents:Agents:<name>` |
| Code execution | The remote sandbox provider, when `Prism:Agents:Sandbox:Remote:Url` names an executor |
| Tenancy and permissions | The tenant is the bearer token's `prism_tenant` claim. `ClaimsPermissionAuthorizer` grants what its `prism_permission` claims name, for its own tenant, or for every tenant with `prism_operator` = `true` |
| HTTP | JWT bearer authentication (`Authentication:Schemes:Bearer`); the server package's routes under `/agents-api` behind it; the operator console under `/console`; `/health/live` and `/health/ready` |
| Telemetry | Prism-Agents' and Prism Gateway's sources and meters; the OTLP exporter only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set |

`PrismAgentsHostComposition` implements `IPrismAgentsComposition`, so the `prism-agents` tool composes the same container from the host's assembly (`--host`, or `PRISM_AGENTS_HOST`, which the image sets). It touches no type of ASP.NET Core.

## Its settings

`Prism:Agents:Host` (`HostSettings.cs`):

| Key | Default | What |
|---|---|---|
| `ApiPrefix` | `/agents-api` | The prefix of the server package's routes |
| `Console`, `ConsolePath`, `ConsoleFiles` | `true`, `/console`, `wwwroot/console` | Whether, where and from which folder the console is served |
| `TenantClaim`, `PermissionClaim`, `OperatorClaim` | `prism_tenant`, `prism_permission`, `prism_operator` | The token's claims the host reads |
| `ToolOperators` | none | The operators of the `prism-agents` tool in the image whom the authoriser grants every permission. The tool's principal is made by the tool, never by a token |
| `OfflineModel:Enabled` | `false` | **Development and smoke tests only:** a scripted model of Prism Gateway's testing package answers every call by rules (`OfflineModel.cs`). The host refuses to start with it outside `Development` |

## Run it

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project hosts/Prism.Agents.Host -- `
  --Prism:Agents:Host:OfflineModel:Enabled=true --Prism:Agents:Host:ConsoleFiles=../../src/Prism.Agents.WebUI.Operator/dist
```

With no connection string the stores and the run host stay in memory, which the runtime allows in `Development` only. `dotnet Prism.Agents.Host.dll probe` asks `/health/ready` and exits 0 when it answers 200: the image's health check, since its base has no shell.

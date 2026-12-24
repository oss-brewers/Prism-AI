# Deployment

This page describes the shapes a deployment of Prism-Agents can take, what each process does, and what it needs around it. The upgrade and
backup procedures are [upgrade](upgrade.md) and [backup and restore](backup-and-restore.md); every setting is in
[the configuration reference](configuration.md).

## Three shapes

| Shape | What it is | Run host | Stores | Needs |
|---|---|---|---|---|
| **Embedded** | Prism-Agents is a library inside your application, which calls `IAgentRunner` itself | In process | In memory (development) or PostgreSQL | A model provider; PostgreSQL in production |
| **Durable** | As embedded, but runs survive a restart and can wait days for an approval; any instance resumes any run | Prism AI Workflow | PostgreSQL | PostgreSQL and a model provider |
| **Server** | Your ASP.NET Core application exposes runs over HTTP with the server package, for other services, a front end or [the operator console](operator-console.md) | Either | PostgreSQL | As above, and your identity provider |

The in-process run host keeps a run in the process that started it: a run that waits for a person, or a process that stops, loses the run's
progress in flight (completed steps are in the journal when the stores are durable). Choose the Prism AI Workflow run host for anything a
person approves, anything that runs longer than a deployment, or more than one instance ([run hosts](../guides/run-hosts.md)).

In production a host refuses the in-memory stores unless `Prism:Agents:Stores:InMemory:AllowInProduction` says so, so that a host with no
durable store fails at start rather than losing runs.

## The reference host on Docker Compose

The repository holds one host of the server shape, [the reference host](../../hosts/Prism.Agents.Host/README.md), and a Docker Compose
deployment of it on one machine, [deploy/](../../deploy/README.md): PostgreSQL over verified TLS, the migration of both schemas, the host with
the operator console, Prism Gateway in process and the Prism AI Workflow run host, and optionally the sandbox executor and an OpenTelemetry
collector. `./deploy.ps1 init` and `./deploy.ps1 up` start it; its README covers tokens and permissions, upgrades, backups and production.
A deployment with tools of its own builds its own host the same way.

## The host's composition

Put your composition of Prism-Agents — the authorizer, the tenant resolver, the stores, the key provider, the run host, the sandbox — in one
public type that implements `IPrismAgentsComposition`, and call it from your host's start. The command-line tool loads your built assembly
(`--host`) and runs the same composition, so `content rekey`, `sandbox probe`, `trace`, the `tenants` commands and `eval` act with exactly
what the host uses, without starting it.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#composition -->
```csharp
// The host's composition of Prism-Agents, in one public type: the host calls it at start, and `prism-agents --host <assembly>` runs
// exactly the same registrations for content rekey, sandbox probe, trace, the tenants commands and eval.
public sealed class SupportComposition : IPrismAgentsComposition
{
    public void Compose(PrismAgentsBuilder agents, IConfiguration configuration)
    {
        agents.Services.AddSingleton<IPermissionAuthorizer, MyAuthorizer>();
        agents
            .UseTenantResolver(TenantResolvers.FromClaim("tenant_id"))
            .AddPostgreSqlStores(configuration)
            .UseKeyProvider<MyKeyProvider>()
            .UsePrismWorkflowHost(configuration, host => host.RunBackgroundServices(RoleOf(configuration)))
            .AddContainerSandbox(configuration);
    }

    // One build, several shapes: the role comes from the deployment's own setting.
    private static RunHostRole RoleOf(IConfiguration configuration) =>
        Enum.TryParse<RunHostRole>(configuration["MyApp:Role"], out var role) ? role : RunHostRole.All;
}
```

```text
prism-agents sandbox probe --host ./bin/Release/net11.0/MyHost.dll --config appsettings.Production.json
```

## The server package

`PrismAI.Agents.Server` maps the runtime's HTTP interface into your ASP.NET Core application. It adds no authentication of its own: every
route is behind your schemes, and it refuses to map its routes on an application with no authentication outside the development
environment.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#program -->
```csharp
var builder = WebApplication.CreateBuilder(args);
var agents = builder.Services.AddPrismAgents(builder.Configuration);
new SupportComposition().Compose(agents, builder.Configuration);
builder.Services.AddPrismAgentsServer();   // the HTTP routes' services and the health checks
builder.Services.AddAuthentication();      // the deployment's own schemes
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapPrismAgents("/agents-api").RequireAuthorization();   // also maps /health/live and /health/ready
```

Each route resolves the caller's tenant from the credential and asks your authorizer for its permission. The routes are listed in
[the HTTP interface](http-api.md) and [the permissions reference](../reference/permissions.md). On the Prism AI Workflow run host,
`app.MapPrismAgentsWorkflowApi(prefix)` also maps that product's approval queue and instance routes, behind a filter that checks the tenant
of every instance and approval. The limits of the routes (body size, open streams per caller, the keep-alive) are `PrismAgentsServerOptions`.

## Roles of a process

With the Prism AI Workflow run host, each process chooses what it runs (`RunBackgroundServices(role)`):

| Role | Starts runs | Executes runs (the dispatcher, approval expiry) | Runs the background services (retention, sweeps, the reaper) |
|---|---|---|---|
| `All` | yes | yes | yes |
| `Starter` | yes, and runs an interactive (streamed) start itself | no | no |
| `Worker` | no | yes | yes |

A small deployment runs two or more instances of `All` behind a load balancer. A larger one runs starters behind the load balancer and
workers apart, scaled on the backlog. The singleton work (retention, sweeps, the reaper) runs under a PostgreSQL advisory lock, so any number
of workers may be started. A process keeps no state another instance needs: any instance resumes any run.

## What each process needs

| Process | Connections | Notes |
|---|---|---|
| Every instance | The application role's connection string (`Prism:Agents:Stores:PostgreSql:ConnectionString`), the model provider through Prism Gateway | Never the owner's connection |
| Instances that read across tenants: workers running retention or tenant deletions, the start-up sweep of a named instance, the operator's routes | Also the management connection (`ManagementConnectionString`) | A login of `prism_agents_management` only ([the database](database.md#roles-and-logins)) |
| The migration job | The owner's connection, once per release | `prism-agents migrate` |
| Instances that run code | A container engine (the container provider) or the address of a sandbox executor (the remote provider) | [Sandbox setup](sandbox-setup.md) |

## Shutdown and health

On a normal stop signal a process accepts no further start, lets the step in flight commit within its grace period
(`Prism:Agents:RunHost:PrismWorkflow:DrainGrace`, 20 seconds), and leaves every run resumable; another instance takes the runs it held.
Give the orchestrator's termination grace period a few seconds more than `DrainGrace`.

Point the load balancer's readiness probe at `/health/ready` and the liveness probe at `/health/live` ([health](health.md)).

## Platforms

Windows, Linux and macOS, and Linux containers, on .NET 11. PostgreSQL 15 to 18. The container sandbox provider needs a Linux container
engine (Docker or Podman); see [sandbox setup](sandbox-setup.md) for the runtimes it supports.

## Checklist for production

- PostgreSQL stores, migrated with `prism-agents migrate`, and every connection over verified TLS ([the database](database.md)).
- A tenant resolver bound to the credential, and an authorizer over your identity provider's roles ([the security model](../security/README.md)).
- A secret provider over your vault, a key provider over your key service, and a redactor if your policy needs one
  ([secrets and content protection](../security/secrets-and-content-protection.md)).
- The Prism AI Workflow run host for approvals and long runs, with at least two instances.
- A sandbox at the isolation level your tenants need, if agents run code ([sandbox setup](sandbox-setup.md)).
- Telemetry exported, the alerts of [the runbook](runbook.md) set up, and the health checks wired to your orchestrator.
- Retention running (`Prism:Agents:Retention:Interval`) and `prism-agents audit verify` on a schedule.
- Backups of the database, the roles, and your keys ([backup and restore](backup-and-restore.md)).

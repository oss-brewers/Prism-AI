# The operator console

The operator console is a browser application for the people who look after a deployment: operators and tenant administrators. It works
entirely through [the HTTP interface](http-api.md), with the signed-in person's own credential, so it can do exactly what that person's
permissions allow and nothing more. It holds no data and adds no sign-in of its own.

> The console is new in 1.0, which is not released yet, and this page describes it as built for 1.0. Its source and its developer's README are in
> `src/Prism.Agents.WebUI.Operator`.

## What it does

| Screen | What an operator can do | Permissions it needs |
|---|---|---|
| Approvals | See the tool calls that wait for approval; open one in full (the tool, its risk, the agent, the run, who may decide, the expiry, and the arguments if the operator may read content); approve, reject with a reason the model reads, or edit the arguments and approve | `approvals.decide`, and `runs.read_content` to see arguments. On the in-process run host, which keeps no queue, the list is read from the runs that wait, which needs `runs.read` |
| Questions | Answer the questions agents asked their user; the answer is checked against the question's schema, in the console and again by the server | `runs.read` to list the runs that wait, and `runs.answer` unless you are the run's user |
| Runs | List the tenant's runs, read a run and what it waits for, watch its events live, read its result, download its files, cancel, suspend and resume it | `runs.read`, `runs.read_content`, `runs.cancel`, `runs.suspend`; `runs.read_all_tenants` for every tenant's runs |
| Your tenant | Edit the tenant's settings, its approval policy and its quotas. A quota above the deployment's ceiling is refused with `settings.exceeds_deployment`, and the console says so | `settings.read`, `settings.write`, `policy.write` |
| Tenants | For an operator of the deployment: list tenants, create, suspend and resume one, request or withdraw its deletion, follow its operations, download its export | `runs.read_all_tenants`, `tenants.manage`, `tenants.export` |

It starts no run and is not a chat interface for end users. A refusal is shown with its code ([error codes](../reference/error-codes.md)).

## Serving it from your host

The console is static files, built into `src/Prism.Agents.WebUI.Operator/dist` by `./build.ps1 webui`. The server package serves them, under
`/console` by default, beside its routes:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/OperatorConsole.cs#map -->
```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapPrismAgentsOperatorConsole(consoleFolder, apiPrefix: "/agents-api");   // served under /console
app.MapPrismAgents("/agents-api").RequireAuthorization();
```

`MapPrismAgentsOperatorConsole` tells the page where the routes are, answers the console's own paths (such as `/console/runs/<id>`) with its
page, and sends a content security policy that allows only your host's origin. The console and the routes share one origin, so no CORS
setting is needed. The console signs in in one of two ways, both your host's own: with the host's cookie, when its authentication gives a
browser one, or with a bearer token that the operator pastes and that the console keeps for the browser tab only.

The [reference host](../../hosts/Prism.Agents.Host/README.md) serves the console at `/console/` (switched off by
`Prism:Agents:Host:Console`), and its [Docker Compose deployment](../../deploy/README.md) prints a token for it with
`./deploy.ps1 token -Operator`. To try it in development, the sample [Server](../../samples/Server) serves the console once it is built and
has a development sign-in; its README shows how.

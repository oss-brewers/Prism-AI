# The server package

`MapPrismAgents` maps the runtime's routes into an ASP.NET Core application: start a run, read it and its events, decide approvals, manage
the tenant ([design 11, section 9](../../../../design/Prism-Agents/design/11-observability-hosting-and-operations.md); the routes are in
[server-openapi.json](../../docs/reference/server-openapi.json)). The application's own authentication and authorization guard them; every
route checks its permission with the registered `IPermissionAuthorizer` and serves the caller's tenant only.

- **Needs:** nothing for the self-test. `SampleHeaderAuthentication.cs` stands for a real scheme, in development only: `X-Sample-User` names
  the caller and `X-Sample-Permissions` lists its permissions. A real host uses its identity provider and maps its roles to permissions.
- **Self-test:** `dotnet run --project samples/Server -- --self-test` hosts the application on ASP.NET Core's in-process test server, starts a
  run over HTTP, reads its result, shows an anonymous caller refused, and exits. No port is opened.
- **Serve:** `dotnet run --project samples/Server` listens on `http://localhost:5080`; then, for example,
  `curl -X POST http://localhost:5080/agents-api/agents/support/runs -H "X-Sample-User: ana" -H "X-Sample-Permissions: runs.start,runs.read,runs.read_content" -H "Content-Type: application/json" -d "{\"input\":\"Where is order 42?\"}"`.
- **Approvals and questions:** with no key, the scripted model answers the first run, calls `refund_order` in the second (it waits for
  the approval of `user:lead`, who may edit its arguments), and asks the user a question in the third (`ask_user`, whose answer must match
  a schema).
- **The operator console:** once it is built (`./build.ps1 webui`), the sample serves it under `http://localhost:5080/console/` with
  `MapPrismAgentsOperatorConsole` ([its README](../../src/Prism.Agents.WebUI.Operator/README.md)); set `Sample:Console` to serve another
  build. For development only, `GET /sample/sign-in?user=<name>&permissions=<p1,p2>` signs that caller in with a cookie (`SameSite=Strict`)
  and opens the console, which then uses the host's sign-in. A request with `X-Sample-User` still uses the header scheme.

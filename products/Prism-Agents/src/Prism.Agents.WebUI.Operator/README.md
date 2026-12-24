# Prism-Agents operator console

A web console for the operators and tenant administrators of a host that runs Prism-Agents. It works through the routes of the server package, `Prism.Agents.Server` (`MapPrismAgents`, [design 11, sections 9 and 9.1](../../../../design/Prism-Agents/design/11-observability-hosting-and-operations.md); the routes are in [server-openapi.json](../../docs/reference/server-openapi.json)):

- **Approvals:**
  - The tool calls that wait for approval, from the run host's queue. On the in-process host, which keeps no queue, they are read from the runs that wait for approval.
  - A request in full: the tool, its risk class, the agent and its version, the run and step, the user the run acts for, the subject and rule, who may decide, the quorum, the expiry and what happens then, the escalation, and the arguments. The arguments are shown only when the operator may read the run's content.
  - The decision: approve, reject with a reason that the model reads, or edit the arguments, have the edit checked against the tool's schema, and approve with it.
- **Questions:** the questions agents asked the user (`ask_user`), shown as the agent's words. An answer is checked against the question's schema before it is sent, and the server checks it again.
- **Runs:**
  - The runs of the operator's tenant by status, agent and session. With `runs.read_all_tenants`, the runs of every tenant.
  - A run's record, and what it waits for.
  - Its live events, over the server's event stream. When the connection drops, the console connects again with `Last-Event-ID`, so no event is missed or shown twice.
  - Its result, and its files, which can be downloaded.
  - Cancel, suspend and resume.
- **Your tenant:** the settings, edited as JSON over the version read, with a conflict kept and resolved. Also the approval policy, and the quotas. A quota above the deployment's ceiling is refused with `settings.exceeds_deployment` (finding R-3), and the console says so.
- **Tenants:** for an operator, the tenants of the deployment. Create, suspend and resume a tenant. Request its deletion (the identifier typed exactly), or withdraw it. Read its operations, and download its export.

The console is an operator's tool. It is not an end-user chat interface or an agent builder, which the requirements leave out (section 12). It starts no run.

The console holds no data of its own and adds no authentication of its own: each screen calls the host with the operator's credential, and the host's authoriser decides what it grants. A refusal is shown with its code: `auth.forbidden` (a permission the credential lacks), `tenant.unresolved` (a credential that names no tenant), and the rest of the error catalogue.

It is a React and TypeScript single-page application built with Vite, as [Prism Gateway's console](../../../Prism-Gateway/src/Prism.Gateway.WebUI/README.md) is. Its only runtime dependencies are `react` and `react-dom`.

## Serve it from a host

`dist/` is static files. The server package serves them, under `/console` by default:

```csharp
app.UseAuthentication();
app.UseAuthorization();
app.MapPrismAgentsOperatorConsole("path/to/Prism.Agents.WebUI.Operator/dist", apiPrefix: "/agents-api");
app.MapPrismAgents("/agents-api").RequireAuthorization();
```

`MapPrismAgentsOperatorConsole`:

- writes the prefix of the routes into the page, so that the console calls them where the host mapped them;
- answers every other path below `/console` with `index.html`, because the console's routes, such as `/console/runs/<id>`, live in the browser;
- sends a content security policy that allows only the host's own origin. The routes stay on their own paths at the same origin, so the console needs no CORS.

The folder must hold a console built with the same base path (see below).

### Try it with the sample server

[samples/Server](../../samples/Server/README.md) serves the console once it is built, and has a development sign-in:

```powershell
./build.ps1 webui                                    # from Prism-Agents: builds src/Prism.Agents.WebUI.Operator/dist
dotnet run --project samples/Server                  # http://localhost:5080
# In a browser: sign in as an operator with every permission of the routes, by the sample's development cookie.
start "http://localhost:5080/sample/sign-in?user=ops&permissions=runs.start,runs.read,runs.read_content,runs.cancel,runs.suspend,runs.answer,approvals.decide,settings.read,settings.write,policy.write,tenants.manage,tenants.export,runs.read_all_tenants"
```

Then choose **Continue with the host's sign-in**. With no model key the sample answers from a scripted model:

- the first run gets an answer;
- the second calls `refund_order`, which waits for the approval of `user:lead`. Sign in again as `user:lead` to decide it;
- the third asks a question whose answer must match a schema.

Start runs with the `curl` line of the sample's README, or with any client of the routes.

### Run the dev server against a host

The dev server serves the console at `http://localhost:5174/console/`. It forwards the routes, `/health` and `/sample` to a host, so the browser sees one origin.

```powershell
cd src/Prism.Agents.WebUI.Operator
npm ci
$env:PRISM_AGENTS_URL = 'http://localhost:5080'   # the default: samples/Server
$env:PRISM_AGENTS_API = '/agents-api'             # the default prefix of the routes
npm run dev
```

## Build

```powershell
./build.ps1 webui                 # from Prism-Agents: npm ci, typegen:check, typecheck, test, licences:check, build
./build.ps1 webui-test            # typecheck and tests
./build.ps1 webui-typegen-check   # the API types against the committed OpenAPI document
./build.ps1 webui-licences        # the bundled packages' licences and notices
```

or step by step, in this folder:

| Command | What it does |
|---|---|
| `npm run typegen` | Writes `src/api/schema.gen.ts` from `docs/reference/server-openapi.json`. Commit the result. |
| `npm run typegen:check` | Fails when `schema.gen.ts` is stale, that is when the OpenAPI document changed |
| `npm run typecheck` | TypeScript, strict. The client's routes are typed by the document's paths, so a route the document does not have does not compile |
| `npm test` | Vitest and Testing Library, against a fake host. `client.test.ts` checks the client's routes against the committed document |
| `npm run licences` | Checks the bundled packages' licences (MIT, Apache-2.0, BSD-2-Clause, BSD-3-Clause, ISC, 0BSD), and writes `THIRD-PARTY-NOTICES.txt` |
| `npm run licences:check` | Does the same check, and fails when the notices file is not current |
| `npm run build` | Writes `dist/`, with the notices file beside the bundle |

The build serves the console under `/console/`. Set `PRISM_WEBUI_BASE` at build time to serve it under another path, and give the same path to `MapPrismAgentsOperatorConsole`:

```powershell
$env:PRISM_WEBUI_BASE = '/ops/'; npm run build
```

The OpenAPI document describes the request bodies and the small responses (`StartedRun`, `OperationStarted`, `ProposedArguments`, `QuotaLimit`). It describes most other responses only as JSON. So the shapes the console reads are written in `src/api/types.ts`, from the records the server serialises. The document types enumerations by their ordinal. The server writes and reads their camel-case names, and the console sends the names.

## Security notes

- **Credentials.** The console uses the host's sign-in, or a bearer token the operator pastes.
  - With the host's sign-in, the browser sends the host's cookie to the console's own origin (`credentials: 'same-origin'`).
  - A token is kept in this tab's session storage only, and is sent only in the `Authorization` header, never in a URL. No cookie is sent with it.
  - Signing out or closing the tab forgets either.
- **Cross-site requests.** Every request carries `X-Requested-With: prism-agents-console`. A host that signs in with cookies should require that header, or an antiforgery token, on the routes that change state. It should also set its cookie `SameSite=Strict` or `Lax`, as the sample does.
- **Display only:** the console reads a token's claims only to show who is signed in. It does not verify the token; the host does.
- **Content:** a question is model output, so the console shows it as the agent's words, as text, never as markup. Arguments and outputs are shown only when the host returns them, which it does only with `runs.read_content`.
- **Local storage** holds nothing.
- **Content security policy:** the page loads scripts and styles only from its own origin, with no inline script or style, and cannot be framed.

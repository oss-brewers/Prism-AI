# Run it locally

**Level:** Beginner → Intermediate · **Status:** Available now, for development. The production-style Docker Compose start and its quick-start guide arrive with WP-4.12 (release R1)

## In short

You can run the current build on your own machine with one command. It starts a PostgreSQL database in a container, applies the database schema, and starts the API host, the background worker and the web client. A dashboard shows the logs, traces and metrics of all of them. You then create the first administrator with a one-time code, sign in, and try the parts that exist today: accounts, workspaces, API keys and administration. This page walks through every step and what to do when one fails.

> Documents, chat and agents are not built yet (see [What works today](../current-status.md)). This page sets up the platform core and the developer loop. For the production-style start with Docker Compose and the first cited answer, see the [quick start](../quickstart.md).

## What you need

| Tool | Version | Why |
|---|---|---|
| **.NET SDK** | 10.0.400 or a later feature band (`global.json` pins `10.0.400` with `rollForward: latestFeature`) | Builds and runs everything |
| **A container runtime** | Docker Desktop, Docker Engine, Podman or another Docker-compatible runtime, running | The application model starts PostgreSQL in a container; tests use containers too |
| **Node.js and npm** | Node.js 22.22.2 or later (or 24.15 or later), npm 10 or later | The React web client and the TypeScript client library |
| **PowerShell** | 7 or later | `build.ps1`. On Linux and macOS, `build.sh` calls the same targets |
| **Git** | Any recent version | Getting the source |

You need nothing else installed globally: the build restores its .NET tools from a local manifest (`.config/dotnet-tools.json`).

Check your versions:

```powershell
dotnet --version     # 10.0.4xx or later
docker info          # must answer: the runtime has to be running
node --version       # v22.22.2 or later
pwsh --version       # 7.x
```

## Step 1 — Get the source

```powershell
git clone https://github.com/oss-brewers/Prism-RAG.git
cd Prism-RAG/Prism-RAG
```

The repository root holds the specifications (`product/`, `design/`, `implementation/`). The code sits in its `Prism-RAG/` folder, the **solution root**, and every command on this page runs from there.

## Step 2 — Restore

```powershell
./build.ps1 restore        # Windows, or anywhere with PowerShell 7
./build.sh restore         # Linux and macOS, same target
```

This restores NuGet packages in *locked mode*: exact versions from the committed lock files, so everyone builds the same thing. It also restores the local .NET tools and runs a clean `npm ci` for the web workspaces.

> **It can take a while.** A clean npm install is the slow part, often several minutes. Let it finish; interrupting it leaves `node_modules` half-populated, and the next restore starts over.

Optionally, build everything once to see that your machine is set up:

```powershell
./build.ps1 build          # the solution with warnings as errors, then the web client
```

## Step 3 — Start the application model

```powershell
dotnet run --project src/Hosts/PrismRag.AppHost
```

`PrismRag.AppHost` is the .NET Aspire *application model*: code that describes the whole system and starts it. In order, it:

1. starts **PostgreSQL 17 with `pgvector`** in a container (`pgvector/pgvector:pg17`) and creates the `prismrag` database;
2. runs **`PrismRag.Migrator`**, which applies the schema and exits;
3. once the migrator has finished, starts **`PrismRag.Api`** (the API host, on `http://localhost:8080`) and **`PrismRag.Worker`** (the background worker), and waits for both to report healthy on `/health/ready`;
4. starts the **web client's development server** (Vite), which forwards API calls to the API host.

The console prints the address of the **Aspire dashboard**, with a login token in the link. Open it. Its *Resources* page lists `postgres`, `migrator`, `api`, `worker` and `web`, with their state, addresses, logs, traces and metrics. The address of the web client is shown on the `web` resource.

What the application model configures for you in development:

| Setting | Value in development |
|---|---|
| Plugins enabled | `testing.memory`, `queue.postgres`, `storage.filesystem`, `secrets.dataprotection` |
| Search index | `memory` (the in-memory test provider; the PostgreSQL search plugin arrives with WP-3.3) |
| Blob store | `filesystem`, rooted at `artifacts/dev/blobs` under the solution root (git-ignored) and shared by both hosts |
| Job queue, event bus, leases | `postgres`, in the same database |
| Secret store | `dataprotection`. In development its key ring is not encrypted; production refuses that |
| Sandbox | `memory` |

These come from the hosts' `appsettings.Development.json` and from environment variables the application model sets, such as `PrismRag__Plugins__JobQueue__Options__ConnectionString`. [Configuration](../operate/configuration.md) explains the keys.

Check that the API host answers. This endpoint needs no sign-in:

```powershell
curl http://localhost:8080/api/v1/system/info
```

It returns the product name, version, environment, the host's roles, the loaded plugins and telemetry information.

## Step 4 — Create the first administrator

A new deployment has **no usable account**: there are no default credentials. While no user exists, the API host makes a **one-time bootstrap code** and writes it to its log at *warning* level:

```
No user exists yet. Create the first administrator with the bootstrap code <code> at POST /api/v1/auth/bootstrap. The code works once.
```

Find it in the dashboard: open the `api` resource's console logs. Then use **one** of these:

**In the web client.** Open the web client's address and go to `/bootstrap`. Enter the code, your e-mail address, a display name and a password.

**With the CLI.** Install it with `dotnet tool install -g PrismAI.RAG.Cli` once a release publishes it, or take a release's self-contained binary; from the source tree, run it with `dotnet run`. Anything after `--` goes to the CLI:

```powershell
dotnet run --project src/Hosts/PrismRag.Cli -- admin bootstrap --server http://localhost:8080 --code <code> --email you@example.com --display-name "Your Name"
```

It asks for the password; add `--password-stdin` to pipe it in from a script. On success it saves the server in your CLI profile and prints the sign-in command.

**With the raw API.** A request without an API key needs the anti-forgery token, so fetch it first and keep the cookie:

```bash
curl -c jar.txt http://localhost:8080/api/v1/auth/antiforgery
# → {"token":"…","headerName":"X-CSRF-TOKEN"}
curl -b jar.txt -c jar.txt -X POST http://localhost:8080/api/v1/auth/bootstrap \
  -H "Content-Type: application/json" -H "X-CSRF-TOKEN: <token>" \
  -d '{"code":"<code>","email":"you@example.com","password":"<password>","displayName":"Your Name"}'
# → 201 Created
```

The administrator gets a personal workspace with the role Owner.

## Step 5 — Try what exists

### In the web client

Sign in at `/sign-in`. Then:

- **Profile**: your name and password;
- **Members**: invite people to the workspace, change roles, remove members;
- **API keys**: create a key (its secret is shown once) and revoke it;
- **Administration** (platform administrators): runtime settings and the audit log.

### With the CLI

To save typing, define a short alias for the session. In PowerShell:

```powershell
function prismrag { dotnet run --project src/Hosts/PrismRag.Cli -- @args }
```

Then:

```powershell
prismrag auth login --email you@example.com      # asks for the password; the server comes from the profile
prismrag auth status                              # deployment, user, workspace and credential
prismrag workspace list                           # the current workspace is marked
prismrag key create --name local-test --scope datasets:read --scope chat:use
prismrag key list
prismrag admin status                             # version, environment, host roles, plugins
prismrag admin config explain --directory src/Hosts/PrismRag.Api --environment Development
prismrag auth logout
```

Every command accepts `--output` (`-o`) to choose the output format and `--profile` to keep several deployments apart. Profiles are stored in the folder named by `PRISMRAG_CONFIG_DIR`, or a per-user default; `PRISMRAG_PROFILE` selects the profile. See [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md) for every command.

### With the API

Signed-in calls use the session cookie and the anti-forgery header, as above. Software uses an **API key** instead. It acts as the key's user in the key's workspace and needs no anti-forgery token:

```bash
curl -H "Authorization: Bearer prismrag_<rest of the key>" http://localhost:8080/api/v1/me
```

 The full surface is in [`openapi/v1.json`](../../openapi/v1.json). See [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md).

## Step 6 — Stop and start again

Press <kbd>Ctrl</kbd>+<kbd>C</kbd> in the console that runs the application model. Aspire stops every process and removes the containers it started.

The application model gives PostgreSQL **no persistent data volume**, so the next start is a fresh deployment: a new database, a new bootstrap code, no users. Blobs under `artifacts/dev/blobs` stay on disk. Delete that folder for a fully clean start.

## Running only the back end

The web client's development server can be left out, which is what the back-end tests do:

```powershell
dotnet run --project src/Hosts/PrismRag.AppHost -- --PrismRag:AppHost:Web=false
```

Running the hosts one by one without the application model is possible, but then you supply the database connection strings and plugin settings yourself. [Configuration](../operate/configuration.md) lists them. For a production-style start, wait for the Docker Compose profiles (WP-4.12 and WP-9.7) described in [Deployment profiles](../operate/deployment-profiles.md).

## Run the tests

Two commands are the everyday loop. Both must pass before any commit:

```powershell
./build.ps1 verify       # formatting, lint, build with warnings as errors, status and dependency checks, contract checks
./build.ps1 test-unit    # .NET unit tests with coverage, then the web tests
```

Run `./build.ps1` with no arguments to list every target. Targets marked `-` do not exist yet. [Building and testing](../contributing/building-and-testing.md) covers single tests, test tiers, coverage and mutation testing.

## When something goes wrong

| Symptom | Likely cause | What to do |
|---|---|---|
| The application model fails at once with a container error | The container runtime is not running, or cannot pull `pgvector/pgvector:pg17` | Start Docker (or your runtime) and check `docker info`; check network access to the image registry |
| `api` or `worker` stays *Waiting* | They wait for the migrator to complete | Open the `migrator` logs; a failed migration stops the start |
| The API host fails to start with a message about plugins | A provider is not set, or a plugin listed in `PrismRag:Plugins:Load:Enabled` is missing | The message names the plugin or the setting at fault, for example `PrismRag:Plugins:BlobStore:Provider`. See [Troubleshooting](../operate/troubleshooting.md) |
| Port 8080 is in use | Another process holds it | Stop that process, or change `applicationUrl` in `src/Hosts/PrismRag.Api/Properties/launchSettings.json` |
| "The bootstrap code is wrong. Use the code the host printed to its log." | The code is mistyped, already used, or from a previous start | Take the code from the current `api` log; each fresh start makes a new one |
| "Send the anti-forgery token from GET /api/v1/auth/antiforgery in the X-CSRF-TOKEN header." | A cookie-based request without the anti-forgery header | Fetch the token first, as in step 4, or use an API key |
| "Use HTTPS: credentials are not accepted over plain HTTP." | The host is running outside the Development environment over HTTP | Run in Development locally, or put TLS in front of the host |
| `restore` takes very long or fails in npm | A slow clean npm install, or an interrupted earlier one | Let it run to the end; if `node_modules` is broken, delete it and restore again |

More in [Troubleshooting](../operate/troubleshooting.md).

## Related

- [What works today](../current-status.md)
- [Workspaces and accounts](../guide/workspaces-and-accounts.md)
- [APIs, SDKs and the CLI](../guide/apis-sdks-and-cli.md)
- [Configuration](../operate/configuration.md) · [Troubleshooting](../operate/troubleshooting.md)
- [Building and testing](../contributing/building-and-testing.md)
- [Solution structure and bootstrap](../../../implementation/00-solution-structure-and-bootstrap.md): prerequisites and build targets as specified

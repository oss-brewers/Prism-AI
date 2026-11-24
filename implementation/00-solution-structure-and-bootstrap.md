# 00 — Solution Structure and Bootstrap

Defines the repository once, so that every work package can refer to projects, folders and build targets by name. WP-0.1 creates exactly this.

## 1. Prerequisites

| Tool | Version | Used for |
|---|---|---|
| .NET SDK | 10.0.4xx (pinned in `global.json`, roll-forward `latestFeature`) | Everything |
| Container runtime | Docker-compatible, with Compose | Test containers, Aspire resources, sandbox |
| Node.js and npm | Node.js 22 LTS or later, npm 10 or later | The React web client and the TypeScript client library (install, lint, type-check, test, build) |
| PowerShell | 7+ | `build.ps1` (a `build.sh` wrapper calls the same targets) |
| Git | Any recent | — |

No other global installation is required: tools are restored from the local tool manifest.

## 2. Repository layout

```
Prism-RAG/
├─ .config/dotnet-tools.json            local tools: dotnet-ef, reportgenerator, dotnet-stryker, kiota
├─ .editorconfig  .gitattributes  .gitignore
├─ README.md  LICENSE                   Apache License 2.0
├─ global.json  nuget.config
├─ Directory.Build.props  Directory.Build.targets  Directory.Packages.props
├─ package.json  package-lock.json      npm workspaces: src/Web/prismrag-web, src/Clients/prismrag-client-ts
├─ .nvmrc  .prettierrc  eslint.config.js  tsconfig.base.json
├─ PrismRag.slnx
├─ build.ps1  build.sh
├─ build/
│  ├─ Plugins.props                     plugin projects referenced by the hosts
│  ├─ coverage-thresholds.json
│  ├─ targets/*.ps1                     one script per build target
│  └─ ci/                               pipeline definitions
├─ openapi/v1.json                      committed API description
├─ deploy/                              generated Compose and Kubernetes assets, dashboards, alert rules
├─ docs/                                user, operator and developer documentation
├─ product/  design/  implementation/   specifications (this material)
├─ references/                          local clones of upstream source used for analysis; git-ignored, never committed
├─ src/
│  ├─ BuildingBlocks/
│  ├─ Modules/
│  ├─ Plugins/
│  ├─ Hosts/
│  ├─ Web/
│  └─ Clients/
└─ tests/
   ├─ fixtures/  cassettes/  eval/
   └─ <test projects>
```

`README.md`, `LICENSE` and `.gitignore` already exist at the repository root. `.gitignore` is written for this layout: project-specific output is ignored by root-anchored path, and `/references/` keeps the local reference clones out of the repository. WP-0.1 extends it when the build introduces a new generated path and does not regenerate it from a template (section 5).

## 3. Projects

All projects target `net10.0` unless noted. "Refs" lists project references only; package references follow from the design.

### 3.1 Building blocks (`src/BuildingBlocks`)

| Project | Purpose | Refs |
|---|---|---|
| `PrismRag.SharedKernel` | `Result`, `Error`, strongly typed ids, `IClock` over `TimeProvider`, guards, domain event base, paging primitives | — |
| `PrismRag.Abstractions` | All ports without Agent Framework types; plugin manifest and builder contracts; port exceptions | SharedKernel |
| `PrismRag.Abstractions.Agents` | Tool provider, node factory and context-provider factory contracts | Abstractions |
| `PrismRag.Infrastructure` | EF Core base context, interceptors, tenancy, outbox and inbox, unit of work, hybrid cache setup, plugin loader, SSRF-guarded HTTP, resilience registration, options validation helpers | Abstractions |
| `PrismRag.Infrastructure.Migrations.Postgres` | EF Core migrations and row-level-security helpers | Infrastructure, all modules |
| `PrismRag.AI` | Agent factory, canvas model, validator and compiler, node executor base, workflow run service, checkpoint store, run event projector, context providers | Abstractions, Abstractions.Agents, Infrastructure, Models.Contracts |
| `PrismRag.Plugins.Sdk` | Base classes and registration helpers for plugin authors; project template | Abstractions, Abstractions.Agents |
| `PrismRag.ServiceDefaults` | OpenTelemetry, health checks, service discovery, default resilience | — |

### 3.2 Modules (`src/Modules/<Name>`)

Each module is two projects. `PrismRag.<Name>.Contracts` holds public commands, queries, DTOs, events and error codes and references only `SharedKernel` (and `Abstractions` where a port type appears in a contract). `PrismRag.<Name>` holds everything else as `internal` and references its own contracts, `Infrastructure`, `Abstractions`, and the **contracts** of the modules it depends on.

| Module | Depends on (contracts) |
|---|---|
| `Identity` | Platform |
| `Platform` | — |
| `Models` | Identity, Platform |
| `Knowledge` | Identity, Models, Platform |
| `Ingestion` | Identity, Knowledge, Models, Platform; `PrismRag.AI` |
| `Compilation` | Identity, Knowledge, Models, Platform; `PrismRag.AI` |
| `Retrieval` | Identity, Knowledge, Models, Platform |
| `Conversations` | Identity, Retrieval, Models, Knowledge, Platform; `PrismRag.AI` |
| `Agents` | Identity, Retrieval, Models, Memory, Knowledge, Platform; `PrismRag.AI` |
| `Memory` | Identity, Models, Platform |
| `Connectors` | Identity, Knowledge, Ingestion, Platform |
| `Channels` | Identity, Conversations, Agents, Platform |

Folder layout inside a module project:

```
PrismRag.<Name>/
├─ Domain/           aggregates, value objects, domain events, domain services
├─ Application/      command and query handlers, application services, validators
├─ Infrastructure/   EF configurations, repositories, background services, adapters
├─ Endpoints/        IEndpointModule and endpoint groups
└─ <Name>Module.cs   AddXxxModule(IServiceCollection) and MapXxxEndpoints(IEndpointRouteBuilder)
```

### 3.3 Plugins (`src/Plugins/<Family>`)

| Family | Projects |
|---|---|
| Search | `PrismRag.Plugins.Search.Postgres`, `.Qdrant`, `.Elasticsearch`, `.OpenSearch`, `.AzureAISearch`, `.VectorData` |
| Storage | `PrismRag.Plugins.Storage.FileSystem`, `.S3`, `.AzureBlob`, `.Gcs` |
| Messaging | `PrismRag.Plugins.Queue.Postgres`, `.Nats`, `.RabbitMq`, `.AzureServiceBus` |
| Cache | `PrismRag.Plugins.Cache.Redis` |
| Secrets | `PrismRag.Plugins.Secrets.DataProtection`, `.AzureKeyVault`, `.Vault` |
| Models | `PrismRag.Plugins.Models.OpenAI`, `.OpenAICompatible`, `.AzureOpenAI`, `.Anthropic`, `.Google`, `.Bedrock`, `.Ollama`, `.RerankHttp` |
| Parsing | `PrismRag.Plugins.Parsing.Text`, `.Web`, `.Office`, `.Pdf`, `.Layout.Onnx`, `.Email`, `.Media`, `.Vision`, `.DocumentIntelligence`, `.Docling`, `.MarkItDown` |
| Processing | `PrismRag.Plugins.Chunking`, `.Enrichment`, `.Compilation`, `.Analysis.Standard`, `.Analysis.Cjk` |
| Agents | `PrismRag.Plugins.Nodes`, `.Tools.Retrieval`, `.Tools.Web`, `.Tools.Http`, `.Tools.Sql`, `.Tools.Code`, `.Tools.Scholar`, `.Tools.Email`, `.Tools.Mcp`, `.WebSearch.<Provider>` |
| Sandbox | `PrismRag.Plugins.Sandbox.Container`, `.Remote` |
| Connectors | `PrismRag.Plugins.Connectors.<Source>` |
| Channels | `PrismRag.Plugins.Channels.<Platform>` |

Plugin projects reference `PrismRag.Plugins.Sdk` only (which brings the abstractions). They never reference modules or `PrismRag.Infrastructure`.

### 3.4 Hosts, web and clients

| Project | Kind | Refs |
|---|---|---|
| `src/Hosts/PrismRag.Api` | ASP.NET Core | All modules, `ServiceDefaults`, plugins from `build/Plugins.props` |
| `src/Hosts/PrismRag.Worker` | Generic host | Same as API |
| `src/Hosts/PrismRag.ParserHost` | Console | `Plugins.Sdk`, parsing plugins |
| `src/Hosts/PrismRag.Migrator` | Console | `Infrastructure.Migrations.Postgres`, search plugins |
| `src/Hosts/PrismRag.Cli` | Console (`prismrag` tool) | `PrismRag.Client` |
| `src/Hosts/PrismRag.AppHost` | Aspire AppHost | Host projects |
| `src/Web/prismrag-web` | npm workspace: React single-page application (TypeScript, Vite). Folders: `src/app`, `src/api`, `src/components`, `src/canvas`, `src/features/<area>`, `src/i18n`, `src/theme`, `src/lib`, `src/embed`, `src/test` | `@prismrag/client` |
| `src/Clients/prismrag-client-ts` | npm workspace `@prismrag/client`: schema types generated from `openapi/v1.json`, typed fetch client, server-sent-event helper | — |
| `src/Clients/PrismRag.Client` | .NET class library (`net8.0;net10.0`) generated with Kiota, plus streaming helpers; used by the CLI and .NET integrators | — |

`PrismRag.Api` embeds the built web client: a publish-time MSBuild target runs `npm ci` and `npm run build --workspace prismrag-web` and copies the output to `wwwroot/`. A property (`BuildWebClient=false`) skips it for back-end-only builds. In development the AppHost runs the Vite dev server as a resource, and Vite proxies API paths to `PrismRag.Api`.

### 3.5 Tests (`tests`)

| Project | Tier | Content |
|---|---|---|
| `PrismRag.Testing` | Library | Fakes, fixtures, builders (design document 10, section 3.1) |
| `PrismRag.Conformance` | Library | Abstract conformance suites |
| `PrismRag.Conformance.Tests` | Conformance | Kits run against the in-memory implementations |
| `<Project>.Tests` (one per `src` project) | Unit, Component | Tests for that project |
| `PrismRag.Plugins.<X>.Tests` | Conformance | Derived conformance classes plus plugin-specific tests |
| `PrismRag.IntegrationTests` | Integration | Cross-module flows on real infrastructure |
| `PrismRag.E2E.Tests` | E2E | Journeys through the public API on the Aspire test host |
| `PrismRag.Security.Tests` | Security | Isolation suite, authorization matrix, SSRF, XSS, sandbox, injection fixtures |
| `PrismRag.ArchitectureTests` | Unit | Dependency and convention rules |
| `PrismRag.FrameworkProbe` | Unit | Compiles against every Agent Framework member the product uses |
| `PrismRag.Evaluation` + `.Tests` | Eval | Evaluation runner and its own tests |
| Web unit and component tests (`*.test.ts`, `*.test.tsx` next to the code in `src/Web/prismrag-web/src` and `src/Clients/prismrag-client-ts/src`) | Unit | Vitest with React Testing Library and Mock Service Worker. In work packages, a suite listed as `XxxTests` under `prismrag-web` (Vitest) is the file `Xxx.test.tsx` |
| `PrismRag.UI.E2E` | UI | Playwright journeys (Playwright for .NET) against the Aspire test host serving the built web client |
| `PrismRag.Benchmarks`, `PrismRag.LoadTests` | Perf | Micro-benchmarks and load scenarios |

## 4. Build files

### 4.1 `global.json`

SDK `10.0.400` with `rollForward: latestFeature`; test runner `Microsoft.Testing.Platform`.

### 4.2 `Directory.Build.props`

| Property | Value |
|---|---|
| `TargetFramework` | `net10.0` |
| `LangVersion` | `latest` (C# 14) |
| `Nullable`, `ImplicitUsings` | `enable` |
| `TreatWarningsAsErrors` | `true` |
| `AnalysisLevel`, `AnalysisMode` | `latest`, `All` (with a reviewed suppression list in `.editorconfig`) |
| `EnforceCodeStyleInBuild` | `true` |
| `GenerateDocumentationFile` | `true` for `src` |
| `ManagePackageVersionsCentrally` | `true` |
| `RestorePackagesWithLockFile`, `RestoreLockedMode` | `true`; locked mode in CI |
| `Deterministic`, `ContinuousIntegrationBuild` | `true` in CI |
| `InvariantGlobalization` | `false` (localisation is required) |
| `IsAotCompatible` | `true` for `SharedKernel`, `Abstractions`, `Client` |
| `InternalsVisibleTo` | Each `src` project to its own `.Tests` project |
| Test projects | `IsTestProject`, `OutputType=Exe`, `UseMicrosoftTestingPlatformRunner=true`, `TestingPlatformDotnetTestSupport=true` |

Analyzers referenced solution-wide: .NET analyzers, the public-API analyzer (for `Abstractions`, `Abstractions.Agents`, `Plugins.Sdk`, `Client`, every `*.Contracts`), the banned-API analyzer (bans `DateTime.Now`/`UtcNow`, `Guid.NewGuid` outside the id factory, `HttpClient` construction outside factories, `Task.Wait`/`.Result`, `Console` outside hosts), xUnit analyzers.

### 4.3 `Directory.Packages.props`

Central versions, grouped. Versions are those verified on 2026-11-23 (design document 01, section 10); WP-0.1 re-verifies each and commits the lock files.

| Group | Packages |
|---|---|
| Agent Framework (stable) | `Microsoft.Agents.AI`, `.Abstractions`, `.Workflows`, `.Workflows.Generators`, `.OpenAI`, `.Anthropic`, `.Harness` — 1.28.0 |
| AI abstractions | `Microsoft.Extensions.AI`, `.OpenAI`, `.Evaluation`, `.Evaluation.Quality`, `.Evaluation.Reporting`, `Microsoft.Extensions.VectorData.Abstractions` — 11.0.1; `ModelContextProtocol`, `.AspNetCore` — 2.4.0; `Microsoft.ML.Tokenizers` (+ data) — 3.0.0; `Microsoft.ML.OnnxRuntime` — 1.32.0 |
| Provider SDKs | `OpenAI` 2.15.0; `Azure.AI.OpenAI` 2.1.0; `Anthropic` 13.13.0; `OllamaSharp` 5.5.2; `Google.GenAI` 2.2.0; `AWSSDK.Extensions.Bedrock.MEAI` 4.0.x |
| Framework-coupled (10.0.x line) | `Microsoft.EntityFrameworkCore.*`, `Npgsql.EntityFrameworkCore.PostgreSQL`, `EFCore.NamingConventions`, `Microsoft.AspNetCore.OpenApi`, `Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Microsoft.AspNetCore.Authentication.*`, `Microsoft.AspNetCore.Mvc.Testing` |
| Platform | `Aspire.*` 17.0.0; `Microsoft.Extensions.Caching.Hybrid` 11.0.1; `Microsoft.Extensions.Http.Resilience` 11.0.1; `Microsoft.FeatureManagement.AspNetCore` 4.8.0; `FluentValidation` 12.2.0; `Scalar.AspNetCore` 3.2.0; `OpenTelemetry.*` 1.21.0; `System.CommandLine` 3.0.0; `Spectre.Console` 0.57.2; `Pgvector.EntityFrameworkCore` 0.3.0 |
| Store clients (plugins) | `Qdrant.Client` 1.20.0; `Elastic.Clients.Elasticsearch` 9.5.3; `OpenSearch.Client` 2.3.0; `CommunityToolkit.VectorData.*` 1.0.x; `AWSSDK.S3` 4.1.2; `Azure.Storage.Blobs` 12.30.2; `NATS.Net` 3.4.1; `StackExchange.Redis` 3.4.35 |
| Documents (plugins) | `PdfPig`; `PDFtoImage` 5.4.0; `DocumentFormat.OpenXml` 3.5.1; `NPOI` 2.8.1; `AngleSharp` 1.10.5; `Markdig` 1.6.0; `MimeKit` 5.0.0; `MsgReader` 6.2.1; `VersOne.Epub` 3.3.6; `SkiaSharp` 4.157.0; `CsvHelper` 34.1.0; `UTF.Unknown` 2.8.0; `jieba.NET` 0.42.2; `Jint` 4.18.1 |
| .NET client generation | `Microsoft.Kiota.Bundle` 2.2.0 |
| Aspire web integration | `Aspire.Hosting.JavaScript` 17.0.0 (runs the Vite dev server from the AppHost) |
| Browser tests | `Microsoft.Playwright` 1.65.1; `Deque.AxeCore.Playwright` 4.14.0 |
| Tests | `xunit.v3` 4.0.3; `Microsoft.Testing.Extensions.CodeCoverage` 18.12.0; `AwesomeAssertions` 9.6.0; `NSubstitute` 6.2.0; `Verify.XunitV3` 33.7.2; `CsCheck` 5.0.1; `Bogus` 35.6.5; `Testcontainers.*` 4.17.0; `WireMock.Net` 2.32.0; `Aspire.Hosting.Testing` 17.0.0; `NetArchTest.eNhancedEdition` 1.4.5; `BenchmarkDotNet` 0.15.8; `Microsoft.Extensions.TimeProvider.Testing` 11.0.1 |

Preview Agent Framework packages are **not** in the central file's default group; an optional adapter project that needs one declares it under a separate, clearly labelled `Preview` item group.

### 4.4 `build/Plugins.props`

An MSBuild item list `PrismRagPlugin` with one entry per plugin project to compile into the hosts, grouped by release. Hosts import it and turn each item into a project reference. Adding a first-party plugin to a build is a one-line change here.

### 4.5 `.editorconfig`

File-scoped namespaces; `var` when the type is apparent; private fields `_camelCase`; expression bodies for single-line members; usings outside the namespace and sorted; severity `error` for naming and async rules (`CA2007` suppressed in application code, enforced in libraries), for unused members and for missing cancellation-token forwarding.

### 4.6 Web workspace

The repository root `package.json` declares npm workspaces `src/Web/prismrag-web` and `src/Clients/prismrag-client-ts`; `package-lock.json` is committed and CI installs with `npm ci`. Versions were verified on the npm registry on 2026-11-24; WP-0.1 re-verifies and locks them.

| Group | Packages |
|---|---|
| Runtime | `react` 19.3.1, `react-dom` 19.3.1, `react-router` 8.5.2, `@tanstack/react-query` 5.108.4, `zustand` 5.1.0, `@fluentui/react-components` 9.75.2, `@fluentui/react-icons` 2.0.347, `i18next` 27.2.6, `react-i18next` 18.0.3 |
| API client | `openapi-fetch` 0.17.0, `eventsource-parser` 4.1.3; dev: `openapi-typescript` 7.13.0 |
| Forms | `@rjsf/core`, `@rjsf/fluentui-rc`, `@rjsf/validator-ajv8` 6.11.1; `react-hook-form` 7.92.0; `zod` 4.6.7 |
| Canvas | `@xyflow/react` 13.0.3, `@dagrejs/dagre` 3.1.3 |
| Content | `react-markdown` 10.1.0, `remark-gfm` 4.0.1, `remark-math` 6.0.0, `rehype-katex` 7.0.1, `rehype-sanitize` 6.0.0, `shiki` 4.6.0, `mermaid` 12.3.0, `pdfjs-dist` 6.5.438, `@monaco-editor/react` 4.7.0, `cytoscape` 3.35.0, `recharts` 3.11.1, `@tanstack/react-virtual` 3.14.28, `dompurify` 3.5.0 |
| Build | `typescript` 7.0.2, `vite` 8.3.8, `@vitejs/plugin-react` 6.3.0 |
| Test | `vitest` 5.1.1, `@vitest/coverage-v8` 5.1.1, `@testing-library/react` 16.3.3, `@testing-library/user-event` 14.6.13, `@testing-library/jest-dom` 8.0.0, `jsdom` 31.0.1, `msw` 3.0.7, `axe-core` 4.14.1 |
| Lint and format | `eslint` 10.15.0, `typescript-eslint` 8.74.0, `eslint-plugin-react-hooks` 7.1.1, `eslint-plugin-jsx-a11y` 6.10.2, `prettier` 3.10.1 |

| File | Content |
|---|---|
| `tsconfig.base.json` | `strict`, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes`, `noImplicitOverride`, `verbatimModuleSyntax`, bundler module resolution, path alias `@/` → `src/` |
| `eslint.config.js` | Flat configuration: type-checked TypeScript rules; React hooks rules; accessibility rules as errors; import-boundary rule (features may not import other features); restricted syntax forbidding `fetch` and `XMLHttpRequest` outside `@prismrag/client`; no `any`; no non-null assertions |
| `.prettierrc` | Formatting; checked in CI |
| `vite.config.ts` | React plugin; dev proxy for `/api`, `/openai`, `/mcp`, `/health`, `/embed` to the API; route-level code splitting; a second library build for `src/embed`; bundle-size budget plugin (entry ≤ 250 kB gzip) |
| `vitest.config.ts` | jsdom environment; setup file (`src/test/setup.ts`) registering Testing Library matchers and Mock Service Worker; coverage provider V8 with reporters `cobertura`, `lcov`, `text-summary`; coverage include `src/**`, exclude `src/test/**`, `src/**/*.d.ts`, generated API types, `src/main.tsx`; thresholds lines 80, branches 70 |
| `src/Clients/prismrag-client-ts` scripts | `generate` (runs `openapi-typescript ../../../openapi/v1.json -o src/schema.d.ts`), `check` (regenerates to a temporary file and fails on any difference) |
| `.nvmrc` | Node.js major version used by CI and developers |

## 5. Bootstrap commands

Run from the repository root. These create the skeleton that WP-0.1 commits; later work packages add projects with the same pattern.

```powershell
# Tooling
dotnet new globaljson --sdk-version 10.0.400 --roll-forward latestFeature
dotnet new tool-manifest
dotnet tool install dotnet-ef
dotnet tool install dotnet-reportgenerator-globaltool
dotnet tool install dotnet-stryker
dotnet tool install Microsoft.OpenApi.Kiota
dotnet new install xunit.v3.templates
dotnet new install Aspire.ProjectTemplates

# Solution and shared build files
dotnet new sln --format slnx --name PrismRag
dotnet new editorconfig
dotnet new nugetconfig
# .gitignore already exists and is written for this layout: extend it, never regenerate it.
# `dotnet new gitignore` would hide build/coverage-thresholds.json (pattern coverage*.json), the *.E2E
# test projects on Windows and macOS (pattern *.e2e) and any folder named artifacts, logs, publish or releases.
# Directory.Build.props, Directory.Build.targets, Directory.Packages.props: author per section 4

# Building blocks
dotnet new classlib -n PrismRag.SharedKernel        -o src/BuildingBlocks/PrismRag.SharedKernel
dotnet new classlib -n PrismRag.Abstractions        -o src/BuildingBlocks/PrismRag.Abstractions
dotnet new classlib -n PrismRag.Abstractions.Agents -o src/BuildingBlocks/PrismRag.Abstractions.Agents
dotnet new classlib -n PrismRag.Infrastructure      -o src/BuildingBlocks/PrismRag.Infrastructure
dotnet new classlib -n PrismRag.AI                  -o src/BuildingBlocks/PrismRag.AI
dotnet new classlib -n PrismRag.Plugins.Sdk         -o src/BuildingBlocks/PrismRag.Plugins.Sdk
dotnet new aspire-servicedefaults -n PrismRag.ServiceDefaults -o src/BuildingBlocks/PrismRag.ServiceDefaults

# Hosts
dotnet new webapi  -n PrismRag.Api        -o src/Hosts/PrismRag.Api --use-minimal-apis
dotnet new worker  -n PrismRag.Worker     -o src/Hosts/PrismRag.Worker
dotnet new console -n PrismRag.ParserHost -o src/Hosts/PrismRag.ParserHost
dotnet new console -n PrismRag.Migrator   -o src/Hosts/PrismRag.Migrator
dotnet new console -n PrismRag.Cli        -o src/Hosts/PrismRag.Cli
dotnet new aspire-apphost -n PrismRag.AppHost -o src/Hosts/PrismRag.AppHost

# Test libraries and first test projects
dotnet new classlib -n PrismRag.Testing     -o tests/PrismRag.Testing
dotnet new classlib -n PrismRag.Conformance -o tests/PrismRag.Conformance
dotnet new xunit3   -n PrismRag.SharedKernel.Tests  -o tests/PrismRag.SharedKernel.Tests
dotnet new xunit3   -n PrismRag.ArchitectureTests   -o tests/PrismRag.ArchitectureTests
dotnet new xunit3   -n PrismRag.FrameworkProbe      -o tests/PrismRag.FrameworkProbe

# Add everything to the solution
Get-ChildItem -Recurse -Filter *.csproj src, tests | ForEach-Object { dotnet sln PrismRag.slnx add $_.FullName }

# Web workspace (React client and TypeScript API client)
npm init -y                                                    # root package.json; then add "private": true and "workspaces"
npm create vite@latest src/Web/prismrag-web -- --template react-ts
New-Item -ItemType Directory src/Clients/prismrag-client-ts/src | Out-Null
# author src/Clients/prismrag-client-ts/package.json (name "@prismrag/client") and the files of section 4.6
npm install                                                    # creates package-lock.json for all workspaces
npm install --workspace prismrag-web @fluentui/react-components @fluentui/react-icons react-router @tanstack/react-query zustand i18next react-i18next "@prismrag/client"
npm install --workspace prismrag-web --save-dev vitest @vitest/coverage-v8 @testing-library/react @testing-library/user-event @testing-library/jest-dom jsdom msw axe-core eslint typescript-eslint eslint-plugin-react-hooks eslint-plugin-jsx-a11y prettier
npm install --workspace @prismrag/client openapi-fetch eventsource-parser
npm install --workspace @prismrag/client --save-dev openapi-typescript

# First verification
dotnet restore --use-lock-file
dotnet build -warnaserror
dotnet test
npm ci
npm run lint --workspaces
npm run typecheck --workspaces
npm run test --workspaces
npm run build --workspace prismrag-web
```

Further web dependencies (forms, canvas, content libraries) are added by the work packages that first use them, at the versions in section 4.6.

**Adding a module** (used from Phase 1 on):

```powershell
$m = 'Identity'
dotnet new classlib -n "PrismRag.$m.Contracts" -o "src/Modules/$m/PrismRag.$m.Contracts"
dotnet new classlib -n "PrismRag.$m"           -o "src/Modules/$m/PrismRag.$m"
dotnet new xunit3   -n "PrismRag.$m.Tests"     -o "tests/PrismRag.$m.Tests"
dotnet add "src/Modules/$m/PrismRag.$m" reference "src/Modules/$m/PrismRag.$m.Contracts" src/BuildingBlocks/PrismRag.Infrastructure
dotnet add "tests/PrismRag.$m.Tests" reference "src/Modules/$m/PrismRag.$m" tests/PrismRag.Testing
```

**Adding a plugin**: `dotnet new prismrag-plugin --kind <port> -n PrismRag.Plugins.<Family>.<Name>` (template delivered by WP-0.5), which creates the plugin project, its test project with the derived conformance class, and the `build/Plugins.props` entry.

## 6. Build targets

`./build.ps1 <target> [-Project <name>] [-Projects <a,b>] [-Configuration Release]`. Each target is a script in `build/targets`; CI calls the same targets.

| Target | Does |
|---|---|
| `restore` | `dotnet restore --locked-mode`; `dotnet tool restore`; `npm ci` |
| `build` | `dotnet build --no-restore -warnaserror`; `web-build` |
| `format` | `dotnet format --verify-no-changes`; `npm run format:check --workspaces` |
| `web-lint` | `npm run lint --workspaces` (ESLint) and `npm run typecheck --workspaces` (`tsc --noEmit`) |
| `web-client-check` | `npm run check --workspace @prismrag/client`: fails when the generated API types differ from `openapi/v1.json` |
| `web-test` | `npm run test --workspaces -- --coverage`: Vitest with Cobertura output under `artifacts/test/web` |
| `web-build` | `npm run build --workspace prismrag-web`: production build with the bundle-size budget |
| `test-unit` | `dotnet test` filtered to `Category=Unit` with coverage; then `web-test` |
| `test-component` | … `Category=Component` |
| `test-conformance` | … `Category=Conformance` (optionally only plugins changed since the merge base) |
| `test-integration` | … `Category=Integration` |
| `test-e2e` | … `Category=E2E` (`-Smoke` for the pull-request subset) |
| `test-security` | … `Category=Security` |
| `test-ui` | Builds the web client, installs browsers, runs `Category=UI` (Playwright for .NET against the Aspire test host) |
| `test-eval` | Runs the evaluation runner and compares with the baseline |
| `arch` | Runs `PrismRag.ArchitectureTests` and `PrismRag.FrameworkProbe` |
| `openapi-check` | Generates the description from `PrismRag.Api` and diffs against `openapi/v1.json`; classifies breaking changes |
| `api-check` | Verifies public-API baselines |
| `coverage` | Merges all .NET coverage files and the web workspace's Cobertura report with ReportGenerator into one Cobertura file + HTML |
| `coverage-gate` | Applies `build/coverage-thresholds.json` to the merged report; computes changed-line coverage against the merge base |
| `mutation` | Runs Stryker.NET on core projects (`-Changed` limits to files changed since the merge base) |
| `bench` | Runs benchmarks and compares with stored baselines |
| `scan` | Vulnerable-package check for NuGet and npm (`npm audit --omit=dev` fails on high or critical), secret scan |
| `pack` | Builds NuGet packages (`Abstractions`, `Plugins.Sdk`, `Conformance`, `Testing`, `Client`) and the npm package `@prismrag/client` |
| `images` | Publishes container images for the API (with the built web client), worker and migrator; generates SBOMs |
| `deploy-assets` | Generates Kubernetes assets from the AppHost; validates the Compose files |
| `verify` | `format`, `web-lint`, `build`, `arch`, `api-check`, `openapi-check`, `web-client-check` |
| `ci-pr` | `restore`, `verify`, `test-unit`, `test-component`, `test-conformance -Changed`, `test-integration`, `coverage`, `coverage-gate`, `test-e2e -Smoke`, `test-security`, `scan` |
| `ci-nightly` | `ci-pr` + full conformance, full end-to-end, `test-ui`, `test-eval`, `bench`, `mutation` |

Test invocation convention (inside the scripts): `dotnet test --solution PrismRag.slnx --filter-trait "Category=<tier>" --coverage --coverage-output-format cobertura --results-directory artifacts/test/<tier> --report-trx`. If the runner's option names differ at the pinned versions, only the scripts change.

## 7. Coverage configuration

`build/coverage-thresholds.json` structure:

```jsonc
{
  "default":  { "line": 85, "branch": 75 },
  "changedLines": { "line": 90 },
  "groups": {
    "core": {
      "line": 95, "branch": 90,
      "assemblies": [ "PrismRag.SharedKernel", "PrismRag.AI", "PrismRag.Identity", "PrismRag.Models", "PrismRag.Knowledge",
                      "PrismRag.Ingestion", "PrismRag.Compilation", "PrismRag.Retrieval", "PrismRag.Conversations",
                      "PrismRag.Agents", "PrismRag.Memory", "PrismRag.Connectors", "PrismRag.Channels", "PrismRag.Platform",
                      "PrismRag.Plugins.Chunking", "PrismRag.Plugins.Analysis.Standard", "PrismRag.Plugins.Nodes" ],
      "excludeNamespaces": [ "*.Infrastructure.Migrations*", "*.Endpoints" ]   // endpoints are covered at the default threshold
    },
    "plugins": { "line": 80, "branch": 70, "assemblies": [ "PrismRag.Plugins.*" ] },
    "web":     { "line": 80, "branch": 70,
                 "paths": [ "src/Web/prismrag-web/src/**", "src/Clients/prismrag-client-ts/src/**" ],   // matched on file paths in the web Cobertura report
                 "excludeFiles": [ "**/src/test/**", "**/*.d.ts", "**/schema.d.ts", "**/main.tsx", "**/*.test.ts", "**/*.test.tsx" ] }
  },
  "exclude": { "files": [ "**/Migrations/**", "**/*.g.cs", "**/Program.cs", "src/Clients/PrismRag.Client/Generated/**" ],
               "attributes": [ "System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute", "System.CodeDom.Compiler.GeneratedCodeAttribute" ] }
}
```

The gate prints one row per assembly, and one row per web workspace (line, branch, threshold, result), and exits non-zero on any failure. A more specific group overrides a more general one. Groups are matched by assembly name for .NET and by source path for the web workspaces; changed-line coverage covers both.

## 8. CI definition

One workflow file per pipeline under `build/ci`, each a thin sequence of `build.ps1` targets on Linux runners with a container runtime.

| Job | Runs | Notes |
|---|---|---|
| `pr` | `ci-pr` | Required check. Sets up the pinned .NET SDK and Node.js. Caches NuGet and npm packages and container images. Publishes test results, coverage HTML and the gate table as a comment |
| `pr-web` | `test-ui` | Only when `src/Web/**`, `src/Clients/prismrag-client-ts/**` or `openapi/**` change. Web lint, type-check, unit tests and the client drift check always run in `pr` |
| `pr-eval` | `test-eval` | Only when retrieval, chunking, parsing, enrichment or prompt files change |
| `pr-mutation` | `mutation -Changed` | Only when core projects change |
| `main` | `ci-pr`, `pack`, `images` | Publishes preview packages and images |
| `nightly` | `ci-nightly` plus a build on the .NET 11 SDK (non-blocking) | Publishes the conformance compatibility table and evaluation report |
| `weekly` | Load, chaos, Live tier, dependency freshness report | Uses secrets for the Live tier |
| `release` | Everything, soak, upgrade test, restore drill, signing | Triggered by tag |

## 9. Conventions

| Topic | Convention |
|---|---|
| Namespaces | Match the project and folder (`PrismRag.Knowledge.Domain`) |
| Visibility | `internal` by default; `public` only in `Abstractions`, `Contracts`, `Plugins.Sdk`, `Client`, `Testing`, `Conformance` |
| Commands and queries | Records `XxxCommand` / `XxxQuery` handled by `XxxHandler` with `Task<Result<T>> HandleAsync(…)`; dispatched through a small in-house dispatcher (no third-party mediator) |
| Errors | `static class <Module>Errors` in the Contracts project with `Error` factories and stable codes |
| Async | Suffix `Async`; every public async method takes a `CancellationToken` |
| Logging | Source-generated `LoggerMessage` methods; event ids in a per-module range |
| Options | `<Feature>Options` with data annotations; `AddOptions<T>().BindConfiguration(path).ValidateDataAnnotations().ValidateOnStart()` |
| Test names | `Method_or_behaviour__condition__expected` in classes named `<TypeUnderTest>Tests`; one behaviour per test |
| Test traits | `[Trait("Category", "<tier>")]` at class level (Unit is the default applied by an assembly-level attribute) |
| Golden files | Next to the test, `<TestClass>.<TestName>.verified.<ext>` |
| Web: files and names | One component per file, `PascalCase.tsx`; hooks `useXxx.ts`; stores `xxxStore.ts`; tests beside the code as `Xxx.test.tsx`; feature folders in kebab-case |
| Web: components | Function components with typed props; no default exports except route modules; side effects in hooks; server data only through TanStack Query hooks in `src/api` |
| Web: state | Server state in the query cache; editor and stream state in Zustand stores with narrow selectors; no global mutable singletons |
| Web: strings | Every user-visible string through the localisation function with a key in the feature's resource file; no string concatenation for sentences |
| Web: tests | Query by role and accessible name; interact through `user-event`; mock the network with Mock Service Worker handlers typed from the API schema; one behaviour per test |
| Commits and branches | Trunk-based; short-lived branches named `wp-<p>-<n>-<slug>`; one work package per pull request where practical |

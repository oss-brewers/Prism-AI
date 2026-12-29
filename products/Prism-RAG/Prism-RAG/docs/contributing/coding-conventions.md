# Coding conventions

**Level:** Beginner → Advanced · **Status:** Available now — the conventions below are in force and most are enforced by analyzers or architecture tests; where the code does not yet follow a planned convention, the page says so

## In short

Prism-RAG is a modular monolith of nine modules: each module is a pair of projects, a public contracts project and an internal implementation, and modules talk to each other only through contracts. Application code does not throw for expected failures; it returns a `Result` carrying an `Error` with a stable code, which the API turns into a problem document. Time, identifiers and outgoing HTTP all come from injectable services, never from static APIs, so that tests can control them; the compiler bans the static ones.

## Module structure

Each module under `src/Modules/<Name>` is two projects:

| Project | Holds | Visibility | References |
|---|---|---|---|
| `PrismRag.<Name>.Contracts` | Commands, queries, request and response DTOs, integration events, error codes | `public` | `PrismRag.SharedKernel` (and `PrismRag.Abstractions` where a port type appears) |
| `PrismRag.<Name>` | Everything else | `internal`, except the module type | Its own contracts, `PrismRag.Infrastructure`, `PrismRag.Abstractions`, and the **contracts** of the modules it depends on |

Inside the implementation project:

```text
PrismRag.<Name>/
├─ Domain/           aggregates, value objects, domain events, domain services
├─ Application/      command and query handlers, application services, validators
├─ Infrastructure/   EF configurations, repositories, background services, adapters
├─ Endpoints/        IEndpointModule and endpoint groups
└─ <Name>Module.cs   AddXxxModule(IServiceCollection) and the endpoint mapping
```

The Knowledge module ([`src/Modules/Knowledge/PrismRag.Knowledge`](../../src/Modules/Knowledge/PrismRag.Knowledge)) is a full example. The architecture tests fail when a module references another module's implementation, when a reference is not on the designed module graph, when there is a cycle, or when a domain type depends on EF Core or ASP.NET Core.

Plugins reference `PrismRag.Plugins.Sdk` only, never a module or `PrismRag.Infrastructure`. See [Extending: writing a plugin](../extending/writing-a-plugin.md). The routes of every module are composed for a host by `src/Server/PrismRag.Server` ([Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md)).

Models are never constructed here: code asks `IModelResolver` for a chat client, an embedding generator or a reranker with a `ModelUse` that names its feature (such as `retrieval.grade`), and Prism Gateway answers. An architecture test fails on a project that constructs a provider's client.

## Results and errors

Expected failures are values, not exceptions. From [`PrismRag.SharedKernel`](../../src/BuildingBlocks/PrismRag.SharedKernel):

- `Result` and `Result<T>` — success, or failure with an `Error`.
- `Error(code, kind, message, metadata)` — `Code` is stable and machine-readable (`dataset.not_found`); callers branch on it, and it never changes once published. `Message` is for people.
- `ErrorKind` decides the HTTP status: `Validation` 400, `Unauthenticated` 401, `Forbidden` 403, `NotFound` 404, `Conflict` 409, `PreconditionFailed` 412, `PayloadTooLarge` 413, `Unprocessable` 422, `RateLimited` 429, `NotImplemented` 501, `DependencyFailed` 502/503/504, `Unexpected` 500.
- `ValidationError` carries messages by field.

Each module declares its codes as constants in its contracts project (for example `AccessErrorCodes.CredentialRequired = "access.credential_required"`) and its `Error` factories in a static `<Module>Errors` class. Every code is listed in the OpenAPI description, and a test fails when one is removed or renamed. The API answers every error, and every unhandled exception, with an RFC 9457 problem document carrying `code`, `retryable` and `traceId`, its title in the language of the request; an unhandled exception says nothing about its cause. Prism Gateway's codes (`model.*`, `gateway.*`) pass through with their own `retryable`.

When the API should not reveal that a resource exists, answer `NotFound`, not `Forbidden`.

## Commands, queries and handlers

Requests go through a small in-house dispatcher, not a third-party mediator ([`Dispatching.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Dispatching/Dispatching.cs)):

- `ICommand<TResult>` and `IQuery<TResult>`, each with exactly one `ICommandHandler<,>` or `IQueryHandler<,>` whose `HandleAsync(request, cancellationToken)` returns `Task<Result<TResult>>`. The plan names them `XxxCommand`, `XxxQuery` and `XxxHandler`.
- The dispatcher runs behaviours around every handler, in order: telemetry, validation, authorization, unit of work.
- Handlers return result types: the architecture tests fail on a handler that returns a bare value.

## Endpoints

- A module contributes an `IEndpointModule` that maps a route group with `MapApiGroup(prefix, tag)`. Routes are mapped under `/rag/v1`. Groups that accept credentials call `.Protected()`, which adds HTTPS enforcement outside development. A route's group (`PrismRagRouteGroups`) follows from its path, so that a host can serve a subset.
- **Every route declares what it requires**, or the tests fail: `RequirePermission(permission, scope, resource kind)`, `RequireSignedIn(reason)`, `RequirePlatformAdmin(reason)` or `AllowAnonymousBecause(reason)`; the permission is a `rag.<resource>.<action>`.
- An action that must be audited adds `.Audited("<action>", "<target kind>", "<route value>")`.
- An endpoint binds a request DTO, calls one command or query, and maps the `Result` to an HTTP result. No business logic in endpoints. Give every endpoint a name (`WithName`) and a response type so that it appears properly in the generated description.
- Request bodies with unknown properties are refused.

## Persistence and tenancy

- One EF Core context per module; a context refuses another module's entities.
- A tenant-owned entity implements `ITenantOwned` (a `tenant_id` column). A named query filter (key `workspace`, a name kept from the platform) restricts every query to the current tenant, saving stamps and checks the tenant, and the database's row-level security enforces the same. `IgnoreQueryFilters` is banned; the one way past the filter is `AcrossWorkspaces()` inside an audited system scope, and endpoints and handlers may not open one.
- Repositories take no tenant parameter: the tenant is ambient, from the caller's credential or the job's envelope.
- Every tenant-owned entity needs an isolation seeder for the security suite, or the suite fails.
- Integration events, jobs and audit records are written through the outbox in the same save as the change.
- Since C7.1 each module context starts from one `Baseline` migration; a change of the schema is a new migration on top of it, in the context that owns the table, and every module's model must equal its migrations (the `*ModelTests`).

## Identifiers and time

- **Strongly typed ids** (`DatasetId`, `DocumentId`, …) are `readonly record struct`s over a `Guid`, implementing `IStronglyTypedId<TSelf>`. They are serialised as plain strings. The tenant is different: `TenantId` is an opaque string of 1 to 64 characters that the host chooses, compared ordinally and never parsed; a subject is a string too.
- **`IdFactory`** is the only place that creates a GUID: time-ordered UUID version 7 from `TimeProvider`. `Guid.NewGuid` is banned.
- **Time** comes from `TimeProvider` (injected; `TimeProvider.System` in production, `FakeTimeProvider` in tests), or from `IClock` in domain code. `DateTime.Now`, `UtcNow`, `Today` and the `DateTimeOffset` equivalents are banned.

## Async

- Async methods end with `Async` and every public async method takes a `CancellationToken`, and forwards it; the architecture tests and analyzers check both.
- Never block on a task: `Task.Wait` and `Task<T>.Result` are banned.
- `ConfigureAwait(false)` is required in libraries (rule CA2007) and not in application code, where it is suppressed in `.editorconfig`.

## Options

**Planned convention:** `<Feature>Options` classes with data annotations, registered with `AddOptions<T>().BindConfiguration(path).ValidateDataAnnotations().ValidateOnStart()`, so that a wrong value stops the host naming the key.

Every setting is under `Prism:Rag:` (environment variables `Prism__Rag__…`); nothing reads the platform's `PrismRag:` root.

**Today:** plugin options are bound and validated with their data annotations by the plugin host at start-up ([`PluginHost.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginHost.cs)); host settings that need checking throw `HostConfigurationException` naming the setting; some module options are bound without validation. New options should follow the planned convention. Every options class appears in [Configuration options](../reference/options.md), which `OptionsDocumentationTests` holds equal to the classes.

## Logging and telemetry

- Log with source-generated `[LoggerMessage]` methods, with event ids in a per-module range. No string interpolation in log calls.
- Never log a secret. A redacting logger masks secret-like property names and every value the secret store has handled, but do not rely on it.
- Activity sources and meters are named `Prism.Rag.<Area>` (for example `Prism.Rag.Retrieval`), or `Prism.Rag.Plugin.<id>` for a plugin (use `PluginTelemetry`); the service defaults subscribe to `Prism.Rag.*` and to `Prism.Gateway`. Their names, units and attributes are a committed list that `TelemetryNamesTests` compares with what the host registers.
- Content is never in a span, log or metric: a question, a passage or an answer appears only as a length or a hash.
- `System.Console` is banned outside host projects; use `ILogger`, or `ITestOutputHelper` in tests.
- Get `HttpClient` from `IHttpClientFactory`; constructing one is banned.

## Style

Set by `.editorconfig` and checked by `format` and the build:

- file-scoped namespaces matching the project and folder (`PrismRag.Knowledge.Domain`);
- `var` when the type is apparent; private fields `_camelCase`; expression bodies for single-line members;
- `using` directives outside the namespace, sorted;
- XML documentation on every public type of a contract assembly (the build generates documentation files for `src`).

## Tests

- Test classes are named `<TypeUnderTest>Tests`; test names follow `Method_or_behaviour__condition__expected`, one behaviour per test.
- The tier is a trait: `[Trait("Category", "<tier>")]` at class level; `Unit` is the default ([Building and testing](building-and-testing.md)).
- No wall clock, no live model, no public internet in the pull-request tiers: use `FakeTimeProvider`, the scripted clients and fakes of `PrismRag.Testing`, in front of Prism Gateway's resolver.
- Real dependencies where behaviour depends on them: PostgreSQL in a container, not a mock.
- Golden files sit next to the test as `<TestClass>.<TestName>.verified.<ext>`.

## TypeScript client conventions

The TypeScript client `src/Clients/prismrag-client-ts` (`@prismrag/client`) is checked by ESLint ([`eslint.config.js`](../../eslint.config.js)), TypeScript in strict mode and Vitest. Its types in `src/schema.d.ts` are generated from `openapi/v1.json` and never edited by hand (`web-client-check`); the hand-written part is the typed fetch client, the event-stream reader and the helpers (`datasets.upload`, `documents.waitForIngestion`, `answers.ask`). No `any`, no non-null assertions; `strict`, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes`. Tests sit beside the code as `*.test.ts` and call the client through a stub of `fetch`.

## Related

- [Quality gates](quality-gates.md) · [Building and testing](building-and-testing.md) · [Repository layout](repository-layout.md)
- [Architecture](../architecture/README.md)
- [Design 01 — Solution structure and conventions](../../../design/design/01-solution-structure-and-conventions.md); [L01 — Contracts](../../../design/low-level-design/L01-contracts.md)

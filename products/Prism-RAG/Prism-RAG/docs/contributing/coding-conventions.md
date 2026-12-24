# Coding conventions

**Level:** Beginner → Advanced · **Status:** Available now — the conventions below are in force and most are enforced by analyzers, architecture tests or lint rules; where the code does not yet follow a planned convention, the page says so

## In short

Prism-RAG is a modular monolith: each module is a pair of projects, a public contracts project and an internal implementation, and modules talk to each other only through contracts. Application code does not throw for expected failures; it returns a `Result` carrying an `Error` with a stable code, which the API turns into a problem document. Time, identifiers and outgoing HTTP all come from injectable services, never from static APIs, so that tests can control them; the compiler bans the static ones. On the web client, features do not import one another, every string goes through the localisation function, and network calls go through the generated client only.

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

The Identity module ([`src/Modules/Identity/PrismRag.Identity`](../../src/Modules/Identity/PrismRag.Identity)) is the fullest example today. The architecture tests fail when a module references another module's implementation, when a reference is not on the designed module graph, when there is a cycle, when a domain type depends on EF Core, ASP.NET Core or the Agent Framework, or when a module project makes anything public besides its module type.

Plugins reference `PrismRag.Plugins.Sdk` only, never a module or `PrismRag.Infrastructure`. See [Extending: writing a plugin](../extending/writing-a-plugin.md).

## Results and errors

Expected failures are values, not exceptions. From [`PrismRag.SharedKernel`](../../src/BuildingBlocks/PrismRag.SharedKernel):

- `Result` and `Result<T>` — success, or failure with an `Error`.
- `Error(code, kind, message, metadata)` — `Code` is stable and machine-readable (`dataset.not_found`); callers branch on it, and it never changes once published. `Message` is for people.
- `ErrorKind` decides the HTTP status: `Validation` 400, `Unauthenticated` 401, `Forbidden` 403, `NotFound` 404, `Conflict` 409, `PreconditionFailed` 412, `PayloadTooLarge` 413, `Unprocessable` 422, `RateLimited` 429, `NotImplemented` 501, `DependencyFailed` 502/503/504, `Unexpected` 500.
- `ValidationError` carries messages by field.

Each module declares its codes as constants in its contracts project (for example `IdentityErrorCodes.HttpsRequired = "auth.https_required"`) and its `Error` factories in a static `<Module>Errors` class. Every code is listed in the OpenAPI description, and a test fails when one is removed or renamed. The API answers every error, and every unhandled exception, with an RFC 9457 problem document carrying `code` and `traceId`; an unhandled exception says nothing about its cause (`internal.error`).

When the API should not reveal that a resource exists, answer `NotFound`, not `Forbidden`.

## Commands, queries and handlers

Requests go through a small in-house dispatcher, not a third-party mediator ([`Dispatching.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Dispatching/Dispatching.cs)):

- `ICommand<TResult>` and `IQuery<TResult>`, each with exactly one `ICommandHandler<,>` or `IQueryHandler<,>` whose `HandleAsync(request, cancellationToken)` returns `Task<Result<TResult>>`. The plan names them `XxxCommand`, `XxxQuery` and `XxxHandler`.
- The dispatcher runs behaviours around every handler, in order: telemetry, validation, authorization, unit of work.
- Handlers return result types: the architecture tests fail on a handler that returns a bare value.

## Endpoints

- A module contributes an `IEndpointModule` that maps a route group with `MapApiGroup(prefix, tag)`. Groups that accept credentials call `.Protected()`, which adds HTTPS enforcement outside development and anti-forgery on state-changing requests.
- **Every route declares what it requires**, or the tests fail: `RequirePermission(permission, scope, resource kind)`, `RequireSignedIn(reason)`, `RequirePlatformAdmin(reason)` or `AllowAnonymousBecause(reason)`.
- An action that must be audited adds `.Audited("<action>", "<target kind>", "<route value>")`.
- An endpoint binds a request DTO, calls one command or query, and maps the `Result` to an HTTP result. No business logic in endpoints. Give every endpoint a name (`WithName`) and a response type so that it appears properly in the generated description.
- Request bodies with unknown properties are refused.

## Persistence and tenancy

- One EF Core context per module, with its own migration history; a context refuses another module's entities.
- A workspace-owned entity implements `IWorkspaceOwned`. A named query filter `workspace` restricts every query to the current workspace, and saving stamps and checks the workspace. `IgnoreQueryFilters` is banned; the one way past the filter is `AcrossWorkspaces()` inside an audited system scope, and endpoints and handlers may not open one.
- Repositories take no workspace-context parameter: the workspace is ambient.
- Every workspace-owned entity needs an isolation seeder for the security suite, or the suite fails.
- Integration events and jobs are written through the outbox in the same save as the change.

## Identifiers and time

- **Strongly typed ids** (`WorkspaceId`, `UserId`, `DatasetId`, …) are `readonly record struct`s over a `Guid`, implementing `IStronglyTypedId<TSelf>`. They are serialised as plain strings.
- **`IdFactory`** is the only place that creates a GUID: time-ordered UUID version 7 from `TimeProvider`. `Guid.NewGuid` is banned.
- **Time** comes from `TimeProvider` (injected; `TimeProvider.System` in production, `FakeTimeProvider` in tests), or from `IClock` in domain code. `DateTime.Now`, `UtcNow`, `Today` and the `DateTimeOffset` equivalents are banned.

## Async

- Async methods end with `Async` and every public async method takes a `CancellationToken`, and forwards it; the architecture tests and analyzers check both.
- Never block on a task: `Task.Wait` and `Task<T>.Result` are banned.
- `ConfigureAwait(false)` is required in libraries (rule CA2007) and not in application code, where it is suppressed in `.editorconfig`.

## Options

**Planned convention:** `<Feature>Options` classes with data annotations, registered with `AddOptions<T>().BindConfiguration(path).ValidateDataAnnotations().ValidateOnStart()`, so that a wrong value stops the host naming the key.

**Today:** plugin options are bound and validated with their data annotations by the plugin host at start-up ([`PluginHost.cs`](../../src/BuildingBlocks/PrismRag.Infrastructure/Plugins/PluginHost.cs)); host settings that need checking throw `HostConfigurationException` naming the setting; `JobWorkerOptions` and the Identity options are bound without validation. New options should follow the planned convention. Every setting a host reads must appear in the reference of [Operating: configuration](../operate/configuration.md).

## Logging and telemetry

- Log with source-generated `[LoggerMessage]` methods, with event ids in a per-module range. No string interpolation in log calls.
- Never log a secret. A redacting logger masks secret-like property names and every value the secret store has handled, but do not rely on it.
- Activity sources and meters are named `PrismRag.<Area>` (for example `PrismRag.Jobs`), or `PrismRag.Plugin.<id>` for a plugin (use `PluginTelemetry`); the service defaults subscribe to `PrismRag.*`.
- `System.Console` is banned outside host projects; use `ILogger`, or `ITestOutputHelper` in tests.
- Get `HttpClient` from `IHttpClientFactory`; constructing one is banned.

## Style

Set by `.editorconfig` and checked by `format` and the build:

- file-scoped namespaces matching the project and folder (`PrismRag.Identity.Domain`);
- `var` when the type is apparent; private fields `_camelCase`; expression bodies for single-line members;
- `using` directives outside the namespace, sorted;
- XML documentation on every public type of a contract assembly (the build generates documentation files for `src`).

## Tests

- Test classes are named `<TypeUnderTest>Tests`; test names follow `Method_or_behaviour__condition__expected`, one behaviour per test.
- The tier is a trait: `[Trait("Category", "<tier>")]` at class level; `Unit` is the default ([Building and testing](building-and-testing.md)).
- No wall clock, no live model, no public internet in the pull-request tiers: use `FakeTimeProvider`, the scripted clients and fakes of `PrismRag.Testing`.
- Real dependencies where behaviour depends on them: PostgreSQL in a container, not a mock.
- Golden files sit next to the test as `<TestClass>.<TestName>.verified.<ext>`.

## Web client conventions

Enforced by ESLint ([`eslint.config.js`](../../eslint.config.js)), TypeScript in strict mode and the tests.

| Topic | Convention |
|---|---|
| Feature boundary | Code under `src/features/<name>/` may import shared code (`components`, `canvas`, `api`, `lib`, `i18n`, `theme`) and its own files, never another feature. The local rule `prismrag/feature-boundary` resolves relative paths and the `@/` alias, so it cannot be dodged with `../`. Shared code moves out of the feature |
| Network | `fetch` and `XMLHttpRequest` are forbidden outside `@prismrag/client`; server data is read only through the TanStack Query hooks in `src/api` |
| Types | No `any`; no non-null assertions; `strict`, `noUncheckedIndexedAccess`, `exactOptionalPropertyTypes` |
| Strings | Every user-visible string goes through the localisation function, with its key in the feature's resource file under `src/i18n/locales/en/` (today `common.json`, `auth.json`, `settings.json`). No sentence is built by concatenation. A pseudo-locale in the tests shows any string that is not in a resource file |
| Accessibility | The `jsx-a11y` rules are errors; the browser journeys run an axe audit (WCAG 2.2 AA) on each page |
| Files and names | One component per file, `PascalCase.tsx`; hooks `useXxx.ts`; stores `xxxStore.ts`; feature folders in kebab-case; no default exports except route modules |
| State | Server state in the query cache; editor and stream state in Zustand stores with narrow selectors; no global mutable singletons |
| Tests | Beside the code as `Xxx.test.tsx`; query by role and accessible name; interact through `user-event`; mock the network with Mock Service Worker handlers typed from the API schema |
| Formatting | Prettier |

## Related

- [Quality gates](quality-gates.md) · [Building and testing](building-and-testing.md) · [Repository layout](repository-layout.md)
- [Architecture: system overview](../architecture/system-overview.md) · [Architecture: domain and data](../architecture/domain-and-data.md) · [Architecture: security model](../architecture/security-model.md)
- [Solution structure and bootstrap, sections 3 and 9](../../../implementation/00-solution-structure-and-bootstrap.md)
- Design document 07, [sections 1 to 3](../../../design/07-api-security-operations.md); [design document 08, front-end design](../../../design/08-frontend-design.md)

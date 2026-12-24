# The conformance kits

`PrismAI.Agents.Conformance` is a test package: abstract xUnit test classes, one suite per extension point, that prove an implementation
behaves like the ones Prism-Agents ships. Prism-Agents runs the same suites against its own stores, run hosts, sandbox providers, tools and
outbound guard on every platform it supports; the results are [the conformance and platform matrix](../conformance/matrix.md). If you write
an adapter — a store on another database, a run host, a sandbox provider, a tool package, an executor — run its suite in your adapter's
test project.

## Install

```text
dotnet add package PrismAI.Agents.Conformance
```

The suites are written for xUnit v3. Your test project references the package, your adapter, and `xunit.v3`.

## How a suite is used

Each suite is an abstract class that takes a fixture. Your test project supplies the fixture, which makes your adapter (and its
dependency, such as a database in a container) and cleans up, and derives one sealed class per suite that takes the fixture as an xUnit
class fixture, as every example below does.

| Rule | What it means for you |
|---|---|
| Real dependencies | Run the suite against the real thing: your database in a container, a real container engine. A fixture that cannot start its dependency should fail, not skip |
| Capabilities | A case that needs a capability your adapter does not declare is skipped with the reason. A case for a capability you declare cannot be skipped, so declare only what is true |
| Categories | The kits' classes are tagged by xUnit traits; tag your derived classes too (the examples use `Conformance`, and `Integration` for those that need a container engine), so your pipeline can run them as a tier |
| Versions | A suite tests one version of the contracts. State in your adapter's notes the version of `PrismAI.Agents.Conformance` it passes |

Run them as any test:

```text
dotnet test --project tests/MyAdapter.Tests -- --filter-trait "Category=Conformance"
```

## The suites

| Suite | For | What it proves, in outline | Base classes |
|---|---|---|---|
| `TCK-STORE` | Each store interface | Round trips; idempotent creation; the step commit's condition; journal replay; the audit chain and its verification; file streaming and checksums; paging; deletion; the concurrent-run quota under contention | `RunStoreConformanceTests`, `StepJournalConformanceTests`, `SessionStoreConformanceTests`, `TenantStoreConformanceTests`, `AuditStoreConformanceTests`, `FileStoreConformanceTests`, `ContextItemStoreConformanceTests`, `TenantDataStoreConformanceTests`, over `IStoreFixture` |
| `TCK-TENANCY` | Every store and, for a SQL database, its schema | No read or write crosses a tenant, with real, guessed and forged identifiers; the database's policies hold for the runtime's login, and reads across tenants work only for the management role | `StoreTenancyConformanceTests`; `TenancyConformance` for the database |
| `TCK-RUNHOST` | `IRunHost` | Idempotent start; stepping; events; parking and answers; cancel and suspend; lifecycle delivery; and for a durable host, resumption on a second instance | `RunHostConformanceTests`, over `IRunHostFixture` |
| `TCK-TOOL` | `IToolProvider` | Valid schemas; a wrong call is answered, not thrown; outbound calls use the guarded client; no credential in a result | `ToolProviderConformanceTests`, over `ToolProviderFixture` |
| `TCK-GUARD` | `IGuardedHttpClientFactory` | The shared vectors: private, loopback, link-local and metadata addresses in every spelling, redirects, TLS, time and size limits | `OutboundGuardConformanceTests`, over `IOutboundGuardFixture` |
| `TCK-SANDBOX` | `ISandboxProvider` | Execution and its limits; the isolation level and its minimum; sessions; files in and out; network | `SandboxProviderConformanceTests`, over `ISandboxFixture` |
| The escape set | A sandbox provider that isolates | Real code tries to reach the host's files, the engine, the network, privileges, other sandboxes, and to exhaust the machine; every attempt must fail ([what each level stops](../security/sandbox-isolation-levels.md)) | `SandboxEscapeTests`, over `ISandboxEscapeFixture` |
| `TCK-EXECUTOR` | A sandbox executor service | The [remote sandbox protocol](../sandbox-protocol.md), versions 1.0 and 1.1: authentication, sessions, execution, files, errors, limits | `ExecutorConformanceTests`, over `IExecutorFixture` |

Model providers are tested by Prism Gateway's own kit.

## An example for each suite

Each example below is compiled and, where it needs no container or database, run with Prism-Agents' documentation tests, against an
implementation that ships with Prism-Agents standing in for yours. Replace that implementation with your adapter.

### `TCK-STORE`

One factory method makes a fresh set of your stores over one state (the journal's commit reads the run store), and one class per store
derives its suite:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#store-fixture -->
```csharp
// TCK-STORE: one factory method that makes a fresh set of your stores. Here, the in-memory stores stand in for yours.
public sealed class MyStoreFixture : IStoreFixture
{
    public ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct)
    {
        var stores = new InMemoryStores(new FakeTimeProvider());
        return ValueTask.FromResult(new StoreSet(stores.Runs, stores.Journal, stores.Sessions, stores.Tenants, stores.Audit, stores.Files)
        {
            ContextItems = stores.ContextItems,
            Data = stores.Data,
        });
    }
}

// One class per suite: each derives the kit's suite and takes the fixture.
[Trait("Category", "Conformance")]
public sealed class MyRunStoreConformance(MyStoreFixture fixture)
    : RunStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyStepJournalConformance(MyStoreFixture fixture)
    : StepJournalConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MySessionStoreConformance(MyStoreFixture fixture)
    : SessionStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyTenantStoreConformance(MyStoreFixture fixture)
    : TenantStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyAuditStoreConformance(MyStoreFixture fixture)
    : AuditStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyFileStoreConformance(MyStoreFixture fixture)
    : FileStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyContextItemStoreConformance(MyStoreFixture fixture)
    : ContextItemStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;

[Trait("Category", "Conformance")]
public sealed class MyTenantDataStoreConformance(MyStoreFixture fixture)
    : TenantDataStoreConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;
```

`ContextItems` and `Data` are optional in a `StoreSet`; an adapter that has them gives them, and their suites fail with a clear message
when they are missing.

### `TCK-TENANCY`

The stores' half runs on the same fixture:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#store-tenancy -->
```csharp
// TCK-TENANCY, the stores' half: one tenant's identifiers find nothing of another's, through every store, on the same fixture.
[Trait("Category", "Conformance")]
public sealed class MyStoreTenancyConformance(MyStoreFixture fixture)
    : StoreTenancyConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;
```

A store on a SQL database also runs the database's half, which checks the schema's policies with the runtime's own login: a query that sets
no tenant sees nothing, a query that sets one tenant sees nothing of another, and the cross-tenant scope is honoured only for the management
role.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#tenancy-database -->
```csharp
// TCK-TENANCY, the database's half, for a store on a SQL database: the shape of its schema, a seed of two tenants, and a connection as the
// runtime's login. Abstract here: it needs the database.
public abstract class MyDatabaseTenancyConformance : TenancyConformance
{
    // Override Schema (the tables, the tenant column, the roles), SeedAsync (two tenants' rows through your stores) and
    // OpenRuntimeConnectionAsync (a connection as the login the runtime uses); override SetTenantAsync and SetScopeAsync
    // if your schema sets the tenant other than the way PostgreSQL's stores do.
}
```

### `TCK-RUNHOST`

The fixture starts your host over the suite's scripted stepper, so the suite controls what each step does, and admits runs to its stores. A
durable host also returns a second instance over the same stores, for the resumption cases; a host that is not durable returns null and those
cases are skipped.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#runhost -->
```csharp
// TCK-RUNHOST: start your host over the suite's stepper, and admit a run to its stores. Here, the in-process host.
public sealed class MyRunHostFixture : IRunHostFixture
{
    public ValueTask<IRunHostUnderTest> StartAsync(IRunStepper stepper, CancellationToken ct)
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.RunHost.InProcess.RetryDelay = TimeSpan.Zero);
        services.Replace(ServiceDescriptor.Singleton(stepper));
        var lifecycle = new RecordingLifecycleHandler();
        services.AddSingleton<IRunLifecycleHandler>(lifecycle);
        return ValueTask.FromResult<IRunHostUnderTest>(new UnderTest(services.BuildServiceProvider(), lifecycle));
    }

    private sealed class UnderTest(ServiceProvider services, RecordingLifecycleHandler lifecycle) : IRunHostUnderTest
    {
        public IRunHost Host { get; } = services.GetRequiredService<IRunHost>();

        public RecordingLifecycleHandler Lifecycle { get; } = lifecycle;

        // The suite's runs are admitted as the runner would admit them: a run record in the host's stores.
        public async ValueTask AdmitAsync(TenantId tenant, RunId run, CancellationToken ct)
        {
            var at = TimeProvider.System.GetUtcNow();
            await services.GetRequiredService<IRunStore>().CreateAsync(tenant, new NewRun
            {
                Id = run,
                Session = SessionId.New(TimeProvider.System),
                SessionDefaults = new NewSession { EntryAgent = "scripted", CreatedAt = at },
                AgentName = "scripted",
                AgentVersion = "1",
                ConfigHash = "c0ffee",
                RequestHash = "request",
                Limits = RunLimits.Default,
                CreatedAt = at,
            }, ct);
        }

        // A durable host returns a second instance over the same stores; a host that is not durable returns null, and the durable cases skip.
        public ValueTask<IRunHost?> StartSecondInstanceAsync(IRunStepper stepper, CancellationToken ct) => ValueTask.FromResult<IRunHost?>(null);

        public ValueTask DisposeAsync() => services.DisposeAsync();
    }
}

[Trait("Category", "Conformance")]
public sealed class MyRunHostConformance(MyRunHostFixture fixture)
    : RunHostConformanceTests<MyRunHostFixture>(fixture), IClassFixture<MyRunHostFixture>;
```

### `TCK-TOOL`

The fixture names your tool provider, calls that are valid and calls that are not; the suite checks that every invalid call is answered with
an error the model can read, never thrown out of the run.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#tool -->
```csharp
// TCK-TOOL: your tool provider, calls that are valid and calls that are not.
public sealed class MyToolFixture : ToolProviderFixture
{
    public override IToolProvider Provider { get; } = new OrderTools();

    public override IReadOnlyList<ToolKitCall> ValidCalls { get; } =
    [
        new("find_order", new Dictionary<string, object?> { ["number"] = "ORD-1042" }),
    ];

    public override IReadOnlyList<ToolKitCall> InvalidCalls { get; } =
    [
        new("find_order", new Dictionary<string, object?> { ["number"] = "nope" }),
        new("find_order", new Dictionary<string, object?>()),
    ];

    public override IServiceProvider Services { get; } = new ServiceCollection().BuildServiceProvider();
}

[Trait("Category", "Conformance")]
public sealed class MyToolConformance(MyToolFixture fixture)
    : ToolProviderConformanceTests<MyToolFixture>(fixture), IClassFixture<MyToolFixture>;
```

### `TCK-GUARD`

For a host that replaces the outbound guard. The fixture makes your factory over the limits, with a resolver the suite controls so that a case
can make a name resolve to the address it needs.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#guard -->
```csharp
// TCK-GUARD: a factory of guarded HTTP clients over the limits and, so that a case can make a name resolve as it needs, a resolver.
// Abstract here: the outbound guard of Prism-Agents passes it in Prism-Agents' own tests; a host that replaces IGuardedHttpClientFactory
// runs it on its own factory.
public sealed class MyGuardFixture : IOutboundGuardFixture
{
    public IGuardedHttpClientFactory CreateFactory(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve = null) =>
        MyGuardedHttpClientFactory.Create(options, resolve);
}

[Trait("Category", "Conformance")]
public abstract class MyGuardConformance() : OutboundGuardConformanceTests<MyGuardFixture>(new MyGuardFixture());
```

### `TCK-SANDBOX`

The fixture makes your provider and gives the suite's programs in a language it runs (`SandboxPrograms.Python` for a Python provider).

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#sandbox -->
```csharp
// TCK-SANDBOX: your provider, and the suite's programs written in a language it runs. Here, the testing package's fake provider and its
// script; a provider of Python passes SandboxPrograms.Python.
public sealed class MySandboxFixture : ISandboxFixture
{
    public SandboxPrograms Programs { get; } = new()
    {
        Language = FakeSandboxProvider.Language,
        PrintHello = "print hello",
        ExitThree = "error failed\nexit 3",
        RunForever = "sleep",
        ReturnInput = "return-input value",
        WriteFile = "write out.txt done",
        ReadFile = "read in.txt",
        Flood = "flood 5000",
        PrintUser = "whoami",
        PrintEnvironment = "env",
        ConnectOut = "connect",
        ForkMany = "fork 200",
        FillDisk = "fill 67108864",
        BurnProcessor = "burn",
        ExhaustMemory = "alloc 1073741824",
    };

    public ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) => ValueTask.FromResult<ISandboxProvider>(new FakeSandboxProvider());
}

[Trait("Category", "Conformance")]
public sealed class MySandboxConformance(MySandboxFixture fixture)
    : SandboxProviderConformanceTests<MySandboxFixture>(fixture), IClassFixture<MySandboxFixture>;
```

### The escape set

Run it against a provider that really isolates, on the engine and runtime you deploy, in your integration tier. A case that succeeds is a
real escape: it fails, and it is not weakened.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#escape -->
```csharp
// The escape set: real code tries to leave a real sandbox, so it runs only against a provider that isolates. Abstract here: it needs a
// container engine. A provider's test project makes it sealed and runs it in its integration tier.
public class MyContainerEscapeFixture : ISandboxEscapeFixture
{
    public SandboxPrograms Programs => SandboxPrograms.Python;

    // The variables a sandbox of your image may hold: the image's own and the provider's. Any other one fails the set.
    public IReadOnlyCollection<string> SandboxVariables { get; } =
        ["GPG_KEY", "HOSTNAME", "LANG", "PATH", "PYTHON_SHA256", "PYTHON_VERSION", "HOME", "NODE_OPTIONS", "PYTHONDONTWRITEBYTECODE", "PYTHONUNBUFFERED"];

    public ValueTask<ISandboxProvider> CreateProviderAsync(CancellationToken ct) =>
        ValueTask.FromResult<ISandboxProvider>(new ContainerSandboxProvider(new ContainerSandboxOptions()));
}

[Trait("Category", "Integration")]
public abstract class MyContainerEscapeTests(MyContainerEscapeFixture fixture) : SandboxEscapeTests<MyContainerEscapeFixture>(fixture);
```

### `TCK-EXECUTOR`

The fixture gives the address of a running executor, a caller's token, and the programs of the executor's provider.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Extending/ConformanceExamples.cs#executor -->
```csharp
// TCK-EXECUTOR: an executor service at an address, a caller's token, and the programs of its provider. Here, the executor over the fake
// provider on the loopback interface.
public sealed class MyExecutorFixture : IExecutorFixture, IAsyncLifetime
{
    private const string CallerToken = "documentation-caller-token-0123456789abcdef";
    private WebApplication? _app;

    public Uri Address { get; private set; } = new("http://127.0.0.1/");

    public string Token => CallerToken;

    public HttpClient Client { get; } = new() { Timeout = TimeSpan.FromMinutes(2) };

    public SandboxPrograms Programs { get; } = new MySandboxFixture().Programs;

    public async ValueTask InitializeAsync()
    {
        _app = ExecutorApplication.Create(["--environment", "Production", "--urls", "http://127.0.0.1:0"], new FakeSandboxProvider(), builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Prism:Agents:Sandbox:Executor:Callers:0:Name"] = "runtime",
                ["Prism:Agents:Sandbox:Executor:Callers:0:Token"] = CallerToken,
            });
            builder.Logging.ClearProviders();
        });
        await _app.StartAsync();
        Address = new Uri(_app.Urls.First().TrimEnd('/') + "/");
        Client.BaseAddress = Address;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }
}

[Trait("Category", "Conformance")]
public sealed class MyExecutorConformance(MyExecutorFixture fixture)
    : ExecutorConformanceTests<MyExecutorFixture>(fixture), IClassFixture<MyExecutorFixture>;
```

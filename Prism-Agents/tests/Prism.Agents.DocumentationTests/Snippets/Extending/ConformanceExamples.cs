using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Conformance.Isolation;
using Prism.Agents.Conformance.Net;
using Prism.Agents.Conformance.Sandbox;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Conformance.Tools;
using Prism.Agents.Hosting;
using Prism.Agents.Sandbox;
using Prism.Agents.Sandbox.Container;
using Prism.Agents.Sandbox.Executor;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tools;

namespace Prism.Agents.DocumentationTests.Snippets.Extending;

// The examples of docs/extending/conformance.md: one per kit of PrismAI.Agents.Conformance, each run here against an implementation that ships
// with Prism-Agents and needs no container or database, as an adapter's own test project runs the kit against the adapter. The kits that need a
// container engine or PostgreSQL to mean anything are abstract here, so they compile and do not run.

#region store-fixture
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
#endregion

#region store-tenancy
// TCK-TENANCY, the stores' half: one tenant's identifiers find nothing of another's, through every store, on the same fixture.
[Trait("Category", "Conformance")]
public sealed class MyStoreTenancyConformance(MyStoreFixture fixture)
    : StoreTenancyConformanceTests<MyStoreFixture>(fixture), IClassFixture<MyStoreFixture>;
#endregion

#region runhost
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
#endregion

#region tool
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
#endregion

// The tool provider of the example: one host function that finds an order.
[SuppressMessage("Trimming", "IL2026", Justification = "Host functions are made by reflection.")]
[SuppressMessage("AOT", "IL3050", Justification = "Host functions are made by reflection.")]
internal sealed class OrderTools : IToolProvider
{
    private static readonly AIFunction[] Functions = [ToolFunctions.Create(FindOrder, "find_order", "Finds an order by its number.")];

    public string Name => "orders";

    public IReadOnlyList<ToolDescriptor> Describe() =>
        [.. Functions.Select(f => new ToolDescriptor { Name = f.Name, Description = f.Description, ParameterSchema = f.JsonSchema, Risk = ToolRisk.ReadOnly })];

    public ValueTask<IReadOnlyList<AIFunction>> CreateToolsAsync(ToolActivationContext context, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<AIFunction>>(Functions);

    private static object FindOrder([Description("The order number, such as ORD-1042.")] string number, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return number.StartsWith("ORD-", StringComparison.Ordinal)
            ? new { number, status = "shipped" }
            : throw new ToolException($"'{number}' is not an order number; it begins with ORD-.", "orders.invalid_number");
    }
}

#region sandbox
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
#endregion

#region escape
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
#endregion

#region executor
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
#endregion

#region guard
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
#endregion

#region tenancy-database
// TCK-TENANCY, the database's half, for a store on a SQL database: the shape of its schema, a seed of two tenants, and a connection as the
// runtime's login. Abstract here: it needs the database.
public abstract class MyDatabaseTenancyConformance : TenancyConformance
{
    // Override Schema (the tables, the tenant column, the roles), SeedAsync (two tenants' rows through your stores) and
    // OpenRuntimeConnectionAsync (a connection as the login the runtime uses); override SetTenantAsync and SetScopeAsync
    // if your schema sets the tenant other than the way PostgreSQL's stores do.
}
#endregion

// A stand-in for the factory of a host's own guard, so that the example compiles.
internal static class MyGuardedHttpClientFactory
{
    public static IGuardedHttpClientFactory Create(OutboundHttpOptions options, Func<string, CancellationToken, ValueTask<IPAddress[]>>? resolve) =>
        throw new NotSupportedException("Return your own guarded client factory here.");
}

using Prism.Agents.Files;
using Prism.Agents.Security;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The in-memory stores of Prism-Agents, sharing one state (design 02, section 11; STO-2, DX-1): for development, tests and the
/// embedded shape that needs no service. They pass the same conformance suites as the durable stores, with the same guards: the step commit is
/// conditional on the run's next step, the audit chain is hashed, and a file's checksum is verified as it is read. Nothing survives the process.</summary>
public sealed class InMemoryStores
{
    /// <summary>Creates the stores.</summary>
    /// <param name="time">The host's clock, for the times the stores set themselves.</param>
    /// <param name="options">The capacity per tenant; the defaults when null.</param>
    /// <param name="content">The redaction of content before it is kept (design 02, section 9); none when null. The in-memory stores encrypt
    /// nothing, since they keep nothing beyond the process.</param>
    /// <param name="files">The limits of a file's write (design 10, section 15); the defaults of <c>Prism:Agents:Files</c> when null.</param>
    public InMemoryStores(TimeProvider time, InMemoryStoreOptions? options = null, ContentProtector? content = null, FileLimits? files = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        var state = new InMemoryStoreState(time, options ?? new InMemoryStoreOptions(), content ?? ContentProtector.None, files ?? FileLimits.Default);
        Runs = new InMemoryRunStore(state);
        Journal = new InMemoryStepJournal(state);
        Sessions = new InMemorySessionStore(state);
        Tenants = new InMemoryTenantStore(state);
        Audit = new InMemoryAuditStore(state);
        Files = new InMemoryFileStore(state);
        ContextItems = new InMemoryContextItemStore(state);
        Data = new InMemoryTenantDataStore(state);
        Management = new InMemoryManagementReader(state);
    }

    /// <summary>What every in-memory store says of itself: <c>in-memory</c>, not durable.</summary>
    public static StoreDescriptor Descriptor { get; } = new("in-memory", Durable: false);

    /// <summary>The runs.</summary>
    public InMemoryRunStore Runs { get; }

    /// <summary>The step journal.</summary>
    public InMemoryStepJournal Journal { get; }

    /// <summary>The sessions and their messages.</summary>
    public InMemorySessionStore Sessions { get; }

    /// <summary>The tenants, their settings and quotas.</summary>
    public InMemoryTenantStore Tenants { get; }

    /// <summary>The audit trail.</summary>
    public InMemoryAuditStore Audit { get; }

    /// <summary>The files.</summary>
    public InMemoryFileStore Files { get; }

    /// <summary>The context items of runs (WP-5.3).</summary>
    public InMemoryContextItemStore ContextItems { get; }

    /// <summary>What a tenant's life needs: retention, erasure and operations (WP-3.10).</summary>
    public InMemoryTenantDataStore Data { get; }

    /// <summary>The reader across tenants, which takes the scope only the authorisation service issues (WP-3.6).</summary>
    public IManagementReader Management { get; }
}

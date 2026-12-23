namespace Prism.Agents.Storage.InMemory;

/// <summary>The in-memory stores of Prism-Agents, sharing one state (design 02, section 11; STO-2, DX-1): for development, tests and the
/// embedded shape that needs no service. They pass the same conformance suites as the durable stores, with the same guards: the step commit is
/// conditional on the run's next step, the audit chain is hashed, and a file's checksum is verified as it is read. Nothing survives the process.</summary>
public sealed class InMemoryStores
{
    /// <summary>Creates the stores.</summary>
    /// <param name="time">The host's clock, for the times the stores set themselves.</param>
    /// <param name="options">The capacity per tenant; the defaults when null.</param>
    public InMemoryStores(TimeProvider time, InMemoryStoreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(time);
        var state = new InMemoryStoreState(time, options ?? new InMemoryStoreOptions());
        Runs = new InMemoryRunStore(state);
        Journal = new InMemoryStepJournal(state);
        Sessions = new InMemorySessionStore(state);
        Tenants = new InMemoryTenantStore(state);
        Audit = new InMemoryAuditStore(state);
        Files = new InMemoryFileStore(state);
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
}

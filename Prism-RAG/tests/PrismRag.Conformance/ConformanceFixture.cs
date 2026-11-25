using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conformance;

/// <summary>
/// The base of the fixture a plugin's test project supplies to a conformance kit. The fixture creates the
/// implementation under test and whatever it runs on (a container, a temporary folder), once per test class.
/// </summary>
public abstract class ConformanceFixture : IAsyncLifetime
{
    /// <summary>
    /// Lets time pass for a case that waits for a lease or a delay to run out. A fixture whose implementation
    /// reads a fake clock moves that clock; the default waits for real.
    /// </summary>
    public virtual Task ElapseAsync(TimeSpan duration, CancellationToken cancellationToken) => Task.Delay(duration, cancellationToken);

    /// <inheritdoc />
    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    /// <inheritdoc />
    public virtual ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }
}

/// <summary>The fixture of <c>TCK-BLOB</c>.</summary>
public abstract class BlobStoreFixture : ConformanceFixture
{
    /// <summary>The store under test.</summary>
    public abstract IBlobStore Store { get; }

    /// <summary>The size of the object of the large-object case. 256 MiB unless a fixture has a reason for less.</summary>
    public virtual long LargeObjectBytes => 256L * 1024 * 1024;

    /// <summary>True for a store that keeps content in the memory of the test process, which the memory bound of the large-object case cannot apply to.</summary>
    public virtual bool HoldsContentInMemory => false;
}

/// <summary>The fixture of <c>TCK-QUEUE</c>.</summary>
public abstract class JobQueueFixture : ConformanceFixture
{
    /// <summary>The queue under test.</summary>
    public abstract IJobQueue Queue { get; }
}

/// <summary>The fixture of <c>TCK-LEASE</c>.</summary>
public abstract class LeaseProviderFixture : ConformanceFixture
{
    /// <summary>The lease provider under test.</summary>
    public abstract ILeaseProvider Leases { get; }
}

/// <summary>The fixture of <c>TCK-BUS</c>.</summary>
public abstract class EventBusFixture : ConformanceFixture
{
    /// <summary>The event bus under test.</summary>
    public abstract IEventBus Bus { get; }
}

/// <summary>The fixture of <c>TCK-SECRET</c>.</summary>
public abstract class SecretStoreFixture : ConformanceFixture
{
    /// <summary>The secret store under test.</summary>
    public abstract ISecretStore Secrets { get; }

    /// <summary>
    /// What the store holds at rest, for the case that checks no value is kept as plaintext. A fixture that
    /// cannot read the store's own storage returns null, and that check is skipped.
    /// </summary>
    public virtual Task<IReadOnlyList<byte[]>?> ReadStoredPayloadsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<byte[]>?>(null);
}

/// <summary>The fixture of <c>TCK-SEARCH</c>.</summary>
public abstract class SearchIndexFixture : ConformanceFixture
{
    /// <summary>The search store under test.</summary>
    public abstract PrismRag.Abstractions.Search.ISearchIndexProvider Provider { get; }

    /// <summary>The number of records of the bulk case. 10,000 unless a fixture has a reason for less.</summary>
    public virtual int BulkRecords => 10_000;

    private Task<SearchKitCorpus>? _corpus;

    /// <summary>The corpus of the kit, written into the store once and shared by the cases that only read.</summary>
    public Task<SearchKitCorpus> CorpusAsync() => _corpus ??= SearchKit.SeedAsync(Provider, CancellationToken.None);
}

/// <summary>What every conformance kit shares.</summary>
/// <typeparam name="TFixture">The fixture of the kit.</typeparam>
public abstract class ConformanceTests<TFixture>(TFixture fixture)
    where TFixture : ConformanceFixture
{
    /// <summary>The fixture.</summary>
    protected TFixture Fixture { get; } = fixture ?? throw new ArgumentNullException(nameof(fixture));

    /// <summary>The cancellation token of the running test.</summary>
    protected static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>A name no other test uses, so that tests that share a fixture do not see one another's data.</summary>
    protected static string Unique(string prefix) => $"{prefix}-{IdFactory.System.NewGuid():N}";

    /// <summary>Skips the running test unless the implementation declares the capability.</summary>
    protected static void Requires<TCapability>(TCapability declared, TCapability required)
        where TCapability : struct, Enum =>
        Assert.SkipUnless(declared.HasFlag(required), $"The implementation does not declare the capability {required}.");
}

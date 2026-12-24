// Lifted from Prism-RAG tests/PrismRag.Conformance/ConformanceFixture.cs: the two types every kit shares, and nothing of the other kits'
// fixtures. Spike: Unique used Prism-RAG's IdFactory; it uses Guid.CreateVersion7 here.
namespace Prism.Agents.Spikes.Sandbox.Tests;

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
    protected static string Unique(string prefix) => $"{prefix}-{Guid.CreateVersion7():N}";

    /// <summary>Skips the running test unless the implementation declares the capability.</summary>
    protected static void Requires<TCapability>(TCapability declared, TCapability required)
        where TCapability : struct, Enum =>
        Assert.SkipUnless(declared.HasFlag(required), $"The implementation does not declare the capability {required}.");
}

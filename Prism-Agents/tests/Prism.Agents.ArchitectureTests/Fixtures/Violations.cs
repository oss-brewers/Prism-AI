#pragma warning disable CA1040, CA1822, CA1034, CA1711, CA1716, CA1030, CA2016, IDE0060
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Prism.Agents.Tenancy;

[assembly: InternalsVisibleTo("Microsoft.Agents.AI")]

// Deliberate violations of the architecture rules, for RuleSelfTests only.
namespace Anthropic
{
    public sealed class Messages;
}

namespace Prism.Agents.ArchitectureTests.Fixtures
{
    public interface IChatClient;

    public sealed class UsesProviderType
    {
        public Anthropic.Messages? Client { get; set; }
    }

    [Experimental("FIXTURE001")]
    public sealed class ExperimentalThing;

    public sealed class UsesExperimental
    {
#pragma warning disable FIXTURE001
        public void Take(ExperimentalThing thing)
        {
        }
#pragma warning restore FIXTURE001
    }

    public sealed class BadAsync
    {
        public Task RunAsync() => Task.CompletedTask;

        public ValueTask<int> Fetch(CancellationToken cancellationToken) => ValueTask.FromResult(1);

        public async void Fire() => await Task.Yield();
    }

    public sealed class GoodAsync : IAsyncDisposable
    {
        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public sealed record ManagementScope;

    public interface IBadStore
    {
        ValueTask<int> GetAsync(string run, TenantId tenant, CancellationToken ct);

        ValueTask PutAsync(TenantId tenant, string run, CancellationToken ct);

        ValueTask<int> CountAsync(ManagementScope scope, CancellationToken ct);
    }

    public interface IManagementReader
    {
        ValueTask<int> CountAsync(ManagementScope scope, CancellationToken ct);
    }

    public sealed class SneakyReader
    {
        public void Read(ManagementScope scope)
        {
        }
    }

    public interface IAgentRunner
    {
        IManagementReader Reader { get; }
    }
}

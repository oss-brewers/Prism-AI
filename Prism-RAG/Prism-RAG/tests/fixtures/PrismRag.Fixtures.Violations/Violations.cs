using Microsoft.AspNetCore.Http;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;

// Each type here breaks exactly one rule, and says which.
#pragma warning disable CA1822 // The members are here to be found by reflection, not to be called.

namespace PrismRag.Fixtures.Violations.Domain
{
    /// <summary>Breaks: a domain type must not depend on the web framework.</summary>
    public sealed class OrderWithHttpContext
    {
        /// <summary>The dependency.</summary>
        public HttpContext? Context { get; set; }
    }

    /// <summary>Breaks nothing: a domain type that depends on the shared kernel only.</summary>
    public sealed class CleanOrder
    {
        /// <summary>A value.</summary>
        public Error? LastError { get; set; }
    }
}

namespace PrismRag.Fixtures.Violations
{
    /// <summary>Stands for the workspace context of the identity module.</summary>
    public interface IWorkspaceContext
    {
        /// <summary>The workspace.</summary>
        string Workspace { get; }
    }

    /// <summary>Breaks: a contract must not expose a type of the web framework.</summary>
    public interface IContractWithFrameworkType
    {
        /// <summary>The exposed type.</summary>
        IFormFile? Upload { get; }
    }

    public sealed class UndocumentedPublicType;

    /// <summary>Breaks: an asynchronous method must end with Async and take a cancellation token.</summary>
    public interface IBadlyNamedService
    {
        /// <summary>No suffix and no token.</summary>
        Task Load();

        /// <summary>The suffix, but no token.</summary>
        Task<int> CountAsync();

        /// <summary>Correct.</summary>
        Task SaveAsync(CancellationToken cancellationToken);
    }

    /// <summary>Breaks nothing: its asynchronous member comes from an interface outside the product.</summary>
    public sealed class ForeignContract : IAsyncDisposable
    {
        /// <inheritdoc />
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Breaks: a repository must not take the workspace context as a parameter.</summary>
    public sealed class OrderRepository
    {
        /// <summary>Takes the context.</summary>
        public string Find(IWorkspaceContext context, string id) => id;

        /// <summary>Correct.</summary>
        public string FindById(string id) => id;
    }

    /// <summary>Breaks: a handler must return a result type.</summary>
    public sealed class CreateOrderHandler
    {
        /// <summary>Returns a bare value.</summary>
        public Task<string> HandleAsync(string command, CancellationToken cancellationToken) => Task.FromResult(command);
    }

    /// <summary>Breaks nothing: a handler that returns a result.</summary>
    public sealed class CancelOrderHandler
    {
        /// <summary>Correct.</summary>
        public Task<Result<string>> HandleAsync(string command, CancellationToken cancellationToken) => Task.FromResult(Result.Success(command));

        /// <summary>Correct too.</summary>
        public Result Handle(string command) => Result.Success();
    }

    /// <summary>The one type a module may make public, were this assembly the module "Violations".</summary>
    public sealed class ViolationsModule;
}

namespace PrismRag.Infrastructure.Tenancy
{
    /// <summary>Stands for the system scope of the infrastructure.</summary>
    public sealed class SystemScope
    {
        /// <summary>Opens a scope.</summary>
        public IDisposable? Begin(string reason) => null;
    }
}

namespace PrismRag.Fixtures.Violations.Reports.Endpoints
{
    /// <summary>Breaks: an endpoint opens a system scope.</summary>
    public sealed class ReportEndpoints(SystemScope scope)
    {
        /// <summary>The use.</summary>
        public IDisposable? Run() => scope.Begin("reports");
    }
}

namespace PrismRag.Fixtures.Violations.Maintenance
{
    /// <summary>Breaks: a request handler opens a system scope.</summary>
    public sealed class PurgeHandler(SystemScope scope)
    {
        /// <summary>The use.</summary>
        public IDisposable? Purge() => scope.Begin("purge");
    }

    /// <summary>Breaks nothing: a scheduler may open a system scope.</summary>
    public sealed class NightlyPurgeJob(SystemScope scope)
    {
        /// <summary>The use.</summary>
        public IDisposable? Run() => scope.Begin("nightly purge");
    }
}

namespace PrismRag.Abstractions.Models
{
    /// <summary>Stands for a model provider's chat client factory.</summary>
    public interface IChatModelFactory
    {
        /// <summary>Makes a client.</summary>
        object CreateChatClient(string model);
    }
}

namespace PrismRag.Fixtures.Violations.Features
{
    /// <summary>Breaks: a feature asks a provider for a client instead of the model resolver.</summary>
    public sealed class DirectModelCaller(IChatModelFactory factory)
    {
        /// <summary>The use.</summary>
        public object Chat() => factory.CreateChatClient("gpt-4o");
    }

    /// <summary>Breaks nothing: a provider plugin implements the factory.</summary>
    public sealed class FixtureProvider : IChatModelFactory
    {
        /// <summary>Makes a client.</summary>
        public object CreateChatClient(string model) => model;
    }
}

namespace PrismRag.Abstractions.Search
{
    /// <summary>Stands for the search index of the port contracts.</summary>
    public interface ISearchIndex
    {
        /// <summary>Searches.</summary>
        Task<object> SearchAsync(object request, CancellationToken cancellationToken);
    }
}

namespace PrismRag.Fixtures.Violations.Search
{
    /// <summary>Breaks: a feature searches the index instead of going through the retrieval service.</summary>
    public sealed class DirectSearcher(PrismRag.Abstractions.Search.ISearchIndex index)
    {
        /// <summary>The search.</summary>
        public Task<object> FindAsync(CancellationToken cancellationToken) => index.SearchAsync("query", cancellationToken);
    }

    /// <summary>Breaks nothing: a store implements the search.</summary>
    public sealed class FixtureStore : PrismRag.Abstractions.Search.ISearchIndex
    {
        /// <summary>Answers nothing.</summary>
        public Task<object> SearchAsync(object request, CancellationToken cancellationToken) => Task.FromResult(request);
    }
}
namespace PrismRag.Fixtures.Violations.Runs.InProcess
{
    /// <summary>Stands for a type of the built-in workflow host, which only its own folder may use.</summary>
    public sealed class SeededHost
    {
        /// <summary>A value.</summary>
        public int Replica { get; set; }
    }

    /// <summary>Breaks nothing: a host type may use another.</summary>
    public sealed class SeededHostPart(SeededHost host)
    {
        /// <summary>The use.</summary>
        public int Replica => host.Replica;
    }
}

namespace PrismRag.Fixtures.Violations.Runs
{
    /// <summary>Breaks: a type outside the built-in host's folder uses a host type.</summary>
    public sealed class ServiceThatKnowsTheHost(InProcess.SeededHost host)
    {
        /// <summary>The use.</summary>
        public int Replica => host.Replica;
    }

    /// <summary>Breaks: the run service executes a workflow itself, here standing for the framework's runner with <see cref="System.Threading.Tasks.Parallel"/>.</summary>
    public sealed class WorkflowRunService
    {
        /// <summary>The use.</summary>
        public void Run() => System.Threading.Tasks.Parallel.Invoke(() => { });
    }
}

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Nodes.Context.Knowledge;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5, runtime: with Prism-RAG stopped, an agent with knowledge does what its design says, through the real context plane (its transport,
/// retries and circuit) to an address where nothing answers: <c>fail</c> ends the run with <c>knowledge.unavailable</c>, <c>continue</c> answers
/// without the passages, <c>say</c> has the model say that the documents could not be consulted; an agent without knowledge in the same solution is
/// unaffected.</summary>
[Trait("Category", "Runtime")]
public sealed class KnowledgeFailureTests : IAsyncLifetime
{
    private PlaneRig _rig = null!;

    public ValueTask InitializeAsync()
    {
        // A port that was free a moment ago: Prism-RAG, stopped.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _rig = PlaneRig.Create(new Uri($"http://127.0.0.1:{port}/"));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    [Fact]
    public async Task Fail_ends_the_run_with_knowledge_unavailable()
    {
        var agent = KnowledgeRig.Agent("hr--strict", KnowledgeRig.Knowledge(onFailure: "fail"));
        await using var host = await KnowledgeRig.HostAsync(_rig.Plane, [agent], [ScriptedResponse.WithText("Never said.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?");

        run.Status.Should().Be(RunStatus.Failed);
        run.Result.Error!.Code.Should().Be(AgentErrorCodes.KnowledgeUnavailable, run.Result.Error.Message);
        host.Model("chat").Requests.Should().BeEmpty("an agent built to answer from documents does not answer without them");
    }

    [Fact]
    public async Task Continue_answers_without_the_passages()
    {
        var agent = KnowledgeRig.Agent("hr--lenient", KnowledgeRig.Knowledge(onFailure: "continue"));
        var logs = new Logs();
        await using var host = await KnowledgeRig.HostAsync(_rig.Plane, [agent], [ScriptedResponse.WithText("Usually twenty-five days.")],
            services: s => s.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Debug)));

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?");

        run.Status.Should().Be(RunStatus.Completed);
        run.Output.Should().Be("Usually twenty-five days.");
        run.Result.Sources.Should().BeEmpty();
        KnowledgeRig.Seen(host).Should().NotContain(t => t.Contains(KnowledgeRuntime.SayUnavailable, StringComparison.Ordinal));
        logs.Lines.Should().Contain(l => l.Contains("Knowledge of the context binding main of workspace acme could not be had: studio.context.unavailable", StringComparison.Ordinal));
    }

    private sealed class Logs : ILoggerProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(Lines);

        public void Dispose()
        {
        }

        private sealed class Logger(System.Collections.Concurrent.ConcurrentQueue<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Enqueue(formatter(state, exception));
        }
    }

    [Fact]
    public async Task Say_has_the_model_say_that_the_documents_could_not_be_consulted()
    {
        var agent = KnowledgeRig.Agent("hr--honest", KnowledgeRig.Knowledge(onFailure: "say"));
        await using var host = await KnowledgeRig.HostAsync(_rig.Plane, [agent], [ScriptedResponse.WithText("I could not consult the documents.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much annual leave do I get?");

        run.Status.Should().Be(RunStatus.Completed);
        KnowledgeRig.Seen(host).Should().Contain(t => t.Contains(KnowledgeRuntime.SayUnavailable, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_says_why_and_an_agent_without_knowledge_is_unaffected()
    {
        var tools = KnowledgeRig.Agent("hr--tooled", KnowledgeRig.Knowledge(mode: "tools", onFailure: "say"));
        var plain = KnowledgeRig.Agent("hr--plain");
        await using var host = await KnowledgeRig.HostAsync(_rig.Plane, [tools, plain],
        [
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = "annual leave" }),
            ScriptedResponse.WithText("The documents could not be consulted."),
            ScriptedResponse.WithText("Hello, Ana."),
        ]);

        var tooled = await KnowledgeRig.AskAsync(host, tools, "How much annual leave do I get?");
        var unaffected = await KnowledgeRig.AskAsync(host, plain, "Say hello.");

        tooled.Status.Should().Be(RunStatus.Completed);
        tooled.ShouldHaveCalled("knowledge_search");
        string.Join("\n", KnowledgeRig.Seen(host)).Should().Contain(KnowledgeRuntime.SayUnavailable);
        unaffected.Status.Should().Be(RunStatus.Completed);
        unaffected.Output.Should().Be("Hello, Ana.");
    }
}

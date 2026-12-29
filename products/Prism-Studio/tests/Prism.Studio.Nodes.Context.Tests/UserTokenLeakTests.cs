using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5, security (<c>SecretLeakTests</c>, extended where the suite has none of that name): the token a run's knowledge retrieves with, which
/// Studio mints for the run's user, is in no event of the run and in no log line of the runtime or the context plane, at any level.</summary>
[Collection(PrismRagCollection.Name)]
[Trait("Category", "Security")]
public sealed class UserTokenLeakTests(PrismRagHost host)
{
    [Fact]
    public async Task A_user_token_is_in_no_event_and_no_log()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var logs = new CapturedLogs();
        await using var rig = PlaneRig.Create(host.Address, corpus.Rig.Key, logs);
        var agent = KnowledgeRig.Agent("hr--quiet", KnowledgeRig.Knowledge(retrieval: corpus.Retrieval, datasets: [corpus.Handbook], mode: "both"));
        await using var agents = await KnowledgeRig.HostAsync(rig.Plane, [agent],
        [
            ScriptedResponse.WithToolCall("knowledge_search", new Dictionary<string, object?> { ["question"] = "parental leave" }),
            ScriptedResponse.WithText("Parental leave is paid for twenty-six weeks [1]."),
        ], services: s => s.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));

        var run = await KnowledgeRig.AskAsync(agents, agent, "How long is parental leave?", "user:bo");

        run.Status.Should().Be(RunStatus.Completed);
        run.Result.Sources.Should().NotBeEmpty();

        // The token for the same principal and key, as the token source cached it for the run's calls.
        var token = await rig.Tokens.MintSharedAsync(KnowledgeRuntime.UserPrincipal(KnowledgeRig.Acme, "user:bo"), "prism-rag", Convert.FromBase64String(corpus.Rig.Key), KnowledgeRig.Ct);
        var signature = token.Split('.')[2];
        var events = string.Join("\n", run.Events.Select(e => JsonSerializer.Serialize(e, e.GetType())));
        events.Should().NotContain(signature);
        JsonSerializer.Serialize(run.Result.Messages).Should().NotContain(signature);
        logs.Lines.Should().NotBeEmpty().And.NotContain(l => l.Contains(signature, StringComparison.Ordinal) || l.Contains("Bearer", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class CapturedLogs : ILoggerProvider
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturedLogs logs, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                logs.Lines.Enqueue($"{category} {formatter(state, exception)} {exception}");
        }
    }
}

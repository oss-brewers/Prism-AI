using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-5.1 and WP-5.3 on the PostgreSQL stores (design 07, sections 2 and 4): a conversation continues across runs and across processes,
/// the session store being the only place history is kept; what a context provider supplied is journalled in <c>run_context_items</c>, and its
/// state is kept with the session.</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlSessionHistoryTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_conversation_continues_across_runs_and_processes_with_its_context_journalled()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app, TimeProvider.System);
        SessionId session;
        TenantRun first;
        await using (var process = await HostAsync(stores, ScriptedSteps.Answer("Order 42 shipped on Monday.")))
        {
            var handle = await process.Runner.StartAsync(new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is order 42?")] }, Ct);
            (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
            session = handle.Session;
            first = new TenantRun(handle.Tenant, handle.Id);
        }

        await using var other = await HostAsync(stores, ScriptedSteps.Answer("Order 43 ships tomorrow."));
        var second = await other.Runner.RunAsync(new RunRequest { Agent = "support", Session = session, Input = [new ChatMessage(ChatRole.User, "And 43?")] }, Ct);

        second.Status.Should().Be(RunStatus.Completed);
        other.Model("helper").Requests.Single().Messages.Select(m => m.Text).Should().Equal(
            "Where is order 42?", "Order 42 shipped on Monday.", "And 43?", "<context source=\"Turns\">\nturn 2\n</context>");
        var history = await stores.Sessions.ReadMessagesAsync(first.Tenant, session, MessageRange.All, Ct).ToListAsync(Ct);
        history.Select(m => m.ToChatMessage().Text).Should().Equal("Where is order 42?", "Order 42 shipped on Monday.", "And 43?", "Order 43 ships tomorrow.");
        var items = await stores.ContextItems.ReadAsync(first.Tenant, first.Run, Ct);
        items.Should().ContainSingle().Which.Content.GetProperty("text").GetString().Should().Contain("turn 1");
        (await stores.ContextItems.ReadAsync(first.Tenant, second.Run, Ct)).Should().ContainSingle().Which.Content.GetProperty("text").GetString().Should().Contain("turn 2",
            "the provider's count was kept with the session and read by the other process");
    }

    private static Task<AgentTestHost> HostAsync(PostgreSqlStores stores, ScriptedResponse answer) =>
        AgentTestHost.Create()
            .WithModel("helper", answer)
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").AddContextProvider(new Turns(), ContextCadence.Step))
            .WithServices(s =>
            {
                s.AddSingleton(stores.Runs);
                s.AddSingleton(stores.Journal);
                s.AddSingleton(stores.Sessions);
                s.AddSingleton(stores.Tenants);
                s.AddSingleton(stores.Audit);
                s.AddSingleton(stores.Files);
                s.AddSingleton(stores.AgentVersions);
                s.AddSingleton(stores.ContextItems);
            })
            .BuildAsync(Ct);

    private sealed record TenantRun(Tenancy.TenantId Tenant, RunId Run);

    // Counts the steps it has been asked for in the session's state, and supplies the count.
    private sealed class Turns : AIContextProvider
    {
        private readonly ProviderSessionState<Count> _state = new(_ => new Count(), nameof(Turns));

        public override IReadOnlyList<string> StateKeys => [nameof(Turns)];

        protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
        {
            var state = _state.GetOrInitializeState(context.Session!);
            state.Value++;
            _state.SaveState(context.Session!, state);
            return ValueTask.FromResult(new AIContext { Messages = [new ChatMessage(ChatRole.User, $"turn {state.Value}")] });
        }

        public sealed class Count
        {
            public int Value { get; set; }
        }
    }
}

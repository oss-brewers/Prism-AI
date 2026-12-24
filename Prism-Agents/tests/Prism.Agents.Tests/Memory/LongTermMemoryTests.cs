using System.Collections.Concurrent;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Memory;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Memory;

/// <summary>WP-5.4: long-term memory (design 07, section 5; MEM-4, MEM-5, MEM-6, MEM-7). Memory is a context provider with a declared scope: the
/// runtime gives it the run's scope at that level, journals it like any other provider, and reaches what it stored when a user is deleted. The
/// provider here is the host's own; the core carries no store for it.</summary>
[Trait("Category", "Component")]
public sealed class LongTermMemoryTests
{
    [Fact]
    public async Task A_fact_stored_in_one_session_is_recalled_in_another_session_of_the_same_user()
    {
        var memory = new FactMemory();
        await using var rig = await MemoryRigAsync(memory, 2);

        await RunAsync(rig, "ana", "Remember: my order number is 42.");
        await RunAsync(rig, "ana", "Which order is mine?");

        rig.Model.Requests[1].Messages[^1].Text.Should().Be("<context source=\"memory\">\nRemembered: my order number is 42.\n</context>");
    }

    [Fact]
    public async Task A_fact_is_not_recalled_for_another_user_or_another_tenant()
    {
        var memory = new FactMemory();
        await using var rig = await MemoryRigAsync(memory, 3, multiTenant: true);

        await RunAsync(rig, "ana", "Remember: my order number is 42.", tenant: "acme");
        await RunAsync(rig, "bob", "Which order is mine?", tenant: "acme");
        await RunAsync(rig, "ana", "Which order is mine?", tenant: "globex");

        rig.Model.Requests.Skip(1).Should().OnlyContain(r => !r.Messages.Any(m => m.Text.Contains("42", StringComparison.Ordinal)),
            "another user's memory, and the same user's in another tenant, are out of scope (MEM-7)");
        memory.Scopes.Should().OnlyContain(s => s.Tenant.Value == "acme" || s.Tenant.Value == "globex");
    }

    public static TheoryData<MemoryScopeLevel, bool, bool, bool> Scopes => new()
    {
        // level, recalled in another session of the same user, for another user, by another agent
        { MemoryScopeLevel.Session, false, false, false },
        { MemoryScopeLevel.User, true, false, false },
        { MemoryScopeLevel.Agent, true, true, false },
        { MemoryScopeLevel.Tenant, true, true, true },
    };

    [Theory]
    [MemberData(nameof(Scopes))]
    public async Task Each_scope_reaches_the_runs_it_covers_and_no_others(MemoryScopeLevel level, bool otherSession, bool otherUser, bool otherAgent)
    {
        var memory = new FactMemory(level);
        await using var rig = await MemoryRigAsync(memory, 4);

        await RunAsync(rig, "ana", "Remember: my order number is 42.");
        await RunAsync(rig, "ana", "Which order is mine?");
        await RunAsync(rig, "bob", "Which order is mine?");
        await RunAsync(rig, "ana", "Which order is mine?", agent: "billing");

        Recalled(rig, 1).Should().Be(otherSession, "another session of the same user");
        Recalled(rig, 2).Should().Be(otherUser, "another user");
        Recalled(rig, 3).Should().Be(otherAgent, "another agent");
        memory.Scopes.Should().OnlyContain(s => s.Level == level && s.Tenant == memory.Scopes.First().Tenant);
    }

    [Fact]
    public async Task Deleting_the_user_removes_what_the_memory_holds()
    {
        var memory = new FactMemory();
        await using var rig = await MemoryRigAsync(memory, 2);
        var tenant = await RunAsync(rig, "ana", "Remember: my order number is 42.");

        foreach (var eraser in rig.Host.Services.GetServices<IUserDataEraser>())
        {
            await eraser.EraseAsync(tenant, new UserId("ana"), Ct);
        }

        await RunAsync(rig, "ana", "Which order is mine?");
        rig.Model.Requests[1].Messages.Should().NotContain(m => m.Text.Contains("42", StringComparison.Ordinal));
        rig.Host.Services.GetServices<IUserDataEraser>().Should().ContainSingle().Which.Should().BeSameAs(memory, "registering the provider registered its eraser");
    }

    [Fact]
    public async Task A_memory_provider_is_journalled_like_any_other_context_provider()
    {
        var memory = new FactMemory();
        await using var rig = await MemoryRigAsync(memory, 2);
        await RunAsync(rig, "ana", "Remember: my order number is 42.");
        var tenant = await RunAsync(rig, "ana", "Which order is mine?");

        var run = (await rig.Runs.ListAsync(tenant, new RunQuery(), Ct)).Items[0];
        var item = (await rig.Host.Services.GetRequiredService<IContextItemStore>().ReadAsync(tenant, run.Id, Ct)).Should().ContainSingle().Subject;
        (item.ProviderKey, item.Cadence, item.Step).Should().Be(("memory", ContextCadence.Step, 0));
        item.Content.GetProperty("text").GetString().Should().Contain("my order number is 42.");
        memory.Stores.Should().Be(2, "the exchange of each run is handed to the memory once, when the run has ended");
    }

    [Fact]
    public void A_scope_holds_only_the_parts_its_level_includes_and_always_the_tenant()
    {
        var tenant = new TenantId("acme");
        var session = new SessionId("s1");
        var user = new UserId("ana");

        MemoryScope.For(MemoryScopeLevel.Tenant, tenant, "support", user, session).Should().Match<MemoryScope>(s => s.Agent == null && s.User == null && s.Session == null && s.Tenant == tenant);
        MemoryScope.For(MemoryScopeLevel.Agent, tenant, "support", user, session).Should().Match<MemoryScope>(s => s.Agent == "support" && s.User == null && s.Session == null);
        MemoryScope.For(MemoryScopeLevel.User, tenant, "support", user, session).Should().Match<MemoryScope>(s => s.User == user && s.Session == null);
        var narrowest = MemoryScope.For(MemoryScopeLevel.Session, tenant, "support", user, session);
        narrowest.At(MemoryScopeLevel.User).Should().Be(MemoryScope.For(MemoryScopeLevel.User, tenant, "support", user, session));
        narrowest.Key.Should().NotBe(narrowest.At(MemoryScopeLevel.User).Key);
        MemoryScope.For(MemoryScopeLevel.User, tenant, "support", null, session).IsComplete.Should().BeFalse("a user's memory needs a user");
        MemoryScope.For(MemoryScopeLevel.Agent, tenant, "support", null, session).IsComplete.Should().BeTrue();
    }

    private static bool Recalled(Rig rig, int request) => rig.Model.Requests[request].Messages.Any(m => m.Text.Contains("my order number is 42.", StringComparison.Ordinal));

    private static Task<Rig> MemoryRigAsync(FactMemory memory, int runs, bool multiTenant = false) =>
        RigAsync([.. Enumerable.Range(0, runs).Select(i => ScriptedSteps.Answer($"Answer {i}."))], a => a.AddMemory(memory), h =>
        {
            h.WithAgent("billing", a => a.WithInstructions("You answer billing questions.").UseModel("scripted/helper").AddMemory(memory));
            h.WithServices(s =>
            {
                new PrismAgentsBuilder(s).AddMemoryProvider(memory);
                if (multiTenant)
                {
                    s.AddSingleton(TenantResolvers.FromClaim("tenant"));
                }
            });
        });

    // Starts a run for a user in a session of its own, and drives it to its end.
    private static async Task<TenantId> RunAsync(Rig rig, string user, string text, string agent = "support", string? tenant = null)
    {
        var handle = await rig.Host.Runner.StartAsync(new RunRequest
        {
            Agent = agent,
            User = new RunPrincipal(new UserId(user)),
            Caller = tenant is null ? null : RunHosts.Caller(tenant),
            Input = [Ask(text)],
        }, Ct);
        var outcomes = await rig.RunAsync(RunCursor.Start(handle.Tenant, handle.Id));
        outcomes[^1].Should().BeOfType<StepOutcome.Finished>();
        return handle.Tenant;
    }

    /// <summary>The host's memory: what a user said to remember, kept by scope and by the run that said it.</summary>
    private sealed class FactMemory(MemoryScopeLevel level = MemoryScopeLevel.User) : MemoryContextProvider(level)
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, (MemoryScope Scope, string Fact)>> _facts = new(StringComparer.Ordinal);
        private int _stores;

        public ConcurrentQueue<MemoryScope> Scopes { get; } = new();

        public int Stores => Volatile.Read(ref _stores);

        public override ValueTask EraseAsync(TenantId tenant, UserId user, CancellationToken ct)
        {
            foreach (var (key, facts) in _facts)
            {
                foreach (var (run, fact) in facts)
                {
                    if (fact.Scope.Tenant == tenant && fact.Scope.User == user)
                    {
                        facts.TryRemove(run, out _);
                    }
                }
            }

            return ValueTask.CompletedTask;
        }

        public override ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct)
        {
            foreach (var key in _facts.Where(f => f.Value.Values.Any(v => v.Scope.Tenant == tenant)).Select(f => f.Key).ToList())
            {
                _facts.TryRemove(key, out _);
            }

            return ValueTask.CompletedTask;
        }

        protected override ValueTask<AIContext> ProvideMemoriesAsync(MemoryScope scope, InvokingContext context, CancellationToken cancellationToken)
        {
            Scopes.Enqueue(scope);
            var facts = _facts.TryGetValue(scope.Key, out var found) ? found.Values.Select(f => f.Fact).ToList() : [];
            return ValueTask.FromResult(facts.Count == 0
                ? new AIContext()
                : new AIContext { Messages = [new ChatMessage(ChatRole.User, "Remembered: " + string.Join(" ", facts))] });
        }

        protected override ValueTask StoreMemoriesAsync(MemoryScope scope, InvokedContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _stores);
            foreach (var message in context.RequestMessages.Where(m => m.Role == ChatRole.User && m.Text.StartsWith("Remember: ", StringComparison.Ordinal)))
            {
                _facts.GetOrAdd(scope.Key, _ => new(StringComparer.Ordinal))[scope.Run!.Value.Value] = (scope, message.Text["Remember: ".Length..]);
            }

            return ValueTask.CompletedTask;
        }
    }
}

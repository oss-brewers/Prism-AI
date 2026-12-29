using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Planes;
using Prism.Studio.Runtime.Flows;
using static Prism.Studio.Nodes.Context.Tests.FlowRig;
using EffectState = Prism.Studio.Effects.EffectState;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>The memory nodes (T10.6; moved from Prism-RAG and re-enabled against the plane's fake of <c>Prism.Studio.Testing</c>): a search of the layer's
/// memory for the run's end user, and a write whose effect is begun in the ledger and whose key is sent, which a step replayed after a recovery does not
/// make again.</summary>
[Trait("Category", "Unit")]
public sealed class MemoryNodeTests
{
    private static readonly Guid Session = Guid.Parse("0194f1a2-0000-7000-8000-000000000001");

    private static Testing.FakeContextPlane Plane()
    {
        var plane = KnowledgeRig.Plane();
        plane.Memories["mem_notes"] =
        [
            new ContextMemoryItem("m1", "semantic", "Ana prefers green tea."),
            new ContextMemoryItem("m2", "episodic", "Ana moved to Leeds in May."),
        ];
        return plane;
    }

    private static object Read(object? extra = null) => Node("recall", "memory-read", Merge(new { binding = "main", memory = "mem_notes" }, extra));

    private static object Write(object? extra = null) => Node("remember", "memory-write", Merge(new { binding = "main", memory = "mem_notes", content = "Asked about {{sys.query}}" }, extra));

    [Fact]
    public async Task Memory_read_searches_for_the_runs_question_and_end_user_and_writes_what_it_holds()
    {
        var plane = Plane();
        await using var services = Services(plane);

        var run = await RunAsync(Chain(Read(new { topN = 2 })), services, Ask("What do I drink?"));

        run.Failures.Should().BeEmpty();
        run.Completed.Should().Contain("recall:default");
        var outputs = run.Outputs("recall");
        outputs.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("id").GetString(), i.GetProperty("type").GetString())).Should().Equal(("m1", "semantic"), ("m2", "episodic"));
        outputs.GetProperty("text").GetString().Should().Be("What is remembered:\n- Ana prefers green tea.\n- Ana moved to Leeds in May.");
        plane.Calls.Should().ContainSingle(c => c.Member == nameof(IContextPlane.SearchMemoryAsync)).Which.By.Subject.Should().Be("user:ana");
    }

    [Fact]
    public async Task Memory_read_keeps_the_types_it_names_and_finding_nothing_takes_the_port_empty()
    {
        await using var services = Services(Plane());

        var episodic = await RunAsync(Chain(Read(new { types = new[] { "episodic" }, query = "Where does {{sys.user_id}} live?", endUser = "bo" })), services, Ask("x"));
        var procedural = await RunAsync(Chain(Read(new { types = new[] { "procedural" } })), services, Ask("x"));
        var blank = await RunAsync(Chain(Read()), services, Ask(string.Empty));

        episodic.Outputs("recall").GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().Equal("m2");
        foreach (var run in new[] { procedural, blank })
        {
            run.Failures.Should().BeEmpty();
            run.Completed.Should().Contain("recall:empty");
            run.Outputs("recall").GetProperty("text").GetString().Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Memory_write_saves_the_rendered_message_as_the_role_tagged_with_the_run_and_sends_its_key()
    {
        var plane = Plane();
        var ledger = new InMemoryRunEffectLedger();
        await using var services = Services(plane, ledger: ledger);

        var run = await RunAsync(Chain(Write(new { role = "assistant" })), services, Ask("green tea", session: Session));

        run.Failures.Should().BeEmpty();
        run.Outputs("remember").GetProperty("written").GetInt32().Should().Be(1);
        var (memory, messages) = plane.MemoryWrites.Should().ContainSingle().Subject;
        memory.Should().Be("mem_notes");
        var message = messages.Should().ContainSingle().Subject;
        (message.Role, message.Content, message.EndUser, message.Session).Should().Be(("assistant", "Asked about green tea", "ana", Session.ToString()));
        plane.MemoryWriteKeys.Should().Equal("run_flow/remember/2/0");
        (await ledger.FindAsync(KnowledgeRig.Acme, Run().Run, "run_flow/remember/2/0", KnowledgeRig.Ct)).Should().Be(EffectState.Completed);
    }

    [Fact]
    public async Task Memory_write_writes_the_messages_it_names_and_nothing_when_it_has_none()
    {
        var plane = Plane();
        await using var services = Services(plane);

        var both = await RunAsync(Chain(Node("remember", "memory-write", new
        {
            binding = "main",
            memory = "mem_notes",
            messages = new object[]
        {
            new { role = "user", content = "{{sys.query}}" }, new { role = "assistant", content = "Noted." }, new { role = "user", content = "" },
        }
        })), services, Ask("I like tea"));
        var none = await RunAsync(Chain(Node("remember", "memory-write", new { binding = "main", memory = "mem_notes" })), services, Ask("x"));

        both.Outputs("remember").GetProperty("written").GetInt32().Should().Be(2);
        plane.MemoryWrites.Should().ContainSingle().Subject.Messages.Select(m => (m.Role, m.Content)).Should().Equal(("user", "I like tea"), ("assistant", "Noted."));
        none.Outputs("remember").GetProperty("written").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_write_replayed_after_a_recovery_is_not_made_again()
    {
        var plane = Plane();
        var finished = new InMemoryRunEffectLedger();
        await finished.BeginAsync(KnowledgeRig.Acme, Run().Run, "run_flow/remember/2/0", KnowledgeRig.Ct);
        await finished.CompleteAsync(KnowledgeRig.Acme, Run().Run, "run_flow/remember/2/0", KnowledgeRig.Ct);
        var begun = new InMemoryRunEffectLedger();
        await begun.BeginAsync(KnowledgeRig.Acme, Run().Run, "run_flow/remember/2/0", KnowledgeRig.Ct);
        await using var afterWrite = Services(plane, ledger: finished);
        await using var duringWrite = Services(plane, ledger: begun);

        var replayed = await RunAsync(Chain(Write()), afterWrite, Ask("tea"));
        var uncertain = await RunAsync(Chain(Write(new { onError = new { retries = 2, action = "branch" } })), duringWrite, Ask("tea"));

        plane.MemoryWrites.Should().BeEmpty("a write the ledger began before is never made again");
        replayed.Failures.Should().BeEmpty();
        replayed.Outputs("remember").GetProperty("written").GetInt32().Should().Be(1, "a write the ledger knows finished gives what it wrote");
        uncertain.Completed.Should().Contain("remember:error");
        uncertain.Outputs("remember").GetProperty("error").GetProperty("code").GetString().Should().Be(NodeEffects.UncertainCode);
        uncertain.Outputs("remember").GetProperty("error").GetProperty("attempts").GetInt32().Should().Be(1, "it is never retried");
    }

    [Fact]
    public async Task A_dry_run_writes_nothing()
    {
        var plane = Plane();
        await using var services = Services(plane);

        var run = await RunAsync(Chain(Write(new { dryRunResult = new { written = 1 } })), services, start: JsonSerializer.SerializeToElement(new { query = "tea", userId = "ana", dryRun = true }));

        run.Failures.Should().BeEmpty();
        plane.MemoryWrites.Should().BeEmpty();
        run.Outputs("remember").GetProperty("written").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_refused_memory_fails_the_node_and_a_node_without_its_memory_or_a_host_without_the_nodes_does_too()
    {
        var plane = Plane();
        plane.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, "No such memory."));
        await using var services = Services(plane);
        await using var empty = new Microsoft.Extensions.DependencyInjection.ServiceCollection().BuildServiceProvider();

        var read = await RunAsync(Chain(Read()), services, Ask("tea"));
        var written = await RunAsync(Chain(Write()), services, Ask("tea"));
        var nameless = await RunAsync(Chain(Node("recall", "memory-read", new { binding = "main" })), services, Ask("tea"));
        var unloaded = await RunAsync(Chain(Write()), empty, Ask("tea"));

        read.Failures.Should().ContainSingle().Which.Should().StartWith(StudioErrors.NotFound);
        written.Failures.Should().ContainSingle().Which.Should().StartWith(StudioErrors.NotFound);
        nameless.Failures.Should().ContainSingle().Which.Should().StartWith(RunLimits.InputFailedCode);
        unloaded.Failures.Should().ContainSingle().Which.Should().StartWith(NodeCodes.Unavailable);
    }

    [Fact]
    public void The_messages_of_a_configuration_are_its_messages_or_its_content_as_its_role()
    {
        MemoryWriteNodeFactory.Messages(JsonSerializer.SerializeToElement(new { content = "x" })).Should().Equal(("user", "x"));
        MemoryWriteNodeFactory.Messages(JsonSerializer.SerializeToElement(new { content = "x", role = "assistant" })).Should().Equal(("assistant", "x"));
        MemoryWriteNodeFactory.Messages(JsonSerializer.SerializeToElement(new { messages = new[] { new { role = "system", content = "y" } } })).Should().Equal(("user", "y"));
        MemoryWriteNodeFactory.Messages(JsonSerializer.SerializeToElement(new { })).Should().BeEmpty();
    }
}

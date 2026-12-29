using Prism.Agents;
using Prism.Agents.Runs;
using Prism.Gateway.Testing;
using Prism.Studio.Planes;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5, runtime against the plane's fake: an agent's memory of a context layer. What the memory holds of the run's user reaches the model
/// before it answers; the exchange is written after the run where the plan's access allows writing; read-only access writes nothing; an outage of the
/// memory leaves the run answering.</summary>
[Trait("Category", "Runtime")]
public sealed class MemoryAgentTests
{
    private static Testing.FakeContextPlane PlaneWithNotes()
    {
        var plane = KnowledgeRig.Plane();
        plane.Memories["mem_notes"] = [new ContextMemoryItem("m1", "semantic", "Ana prefers answers in bullet points.")];
        return plane;
    }

    [Fact]
    public async Task Read_only_access_supplies_the_memory_and_writes_nothing()
    {
        var plane = PlaneWithNotes();
        var agent = KnowledgeRig.Agent("hr--reader", KnowledgeRig.Memory("read"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("- Twenty-five days.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "How much leave do I get?");

        run.Status.Should().Be(RunStatus.Completed);
        string.Join("\n", KnowledgeRig.Seen(host)).Should().Contain("Ana prefers answers in bullet points.");
        plane.MemoryWrites.Should().BeEmpty("read-only access writes nothing");
        plane.Calls.Where(c => c.Member == nameof(IContextPlane.SearchMemoryAsync)).Should().ContainSingle().Which.By.Subject.Should().Be("user:ana");
    }

    [Fact]
    public async Task Read_and_write_access_writes_the_exchange_after_the_run()
    {
        var plane = PlaneWithNotes();
        var agent = KnowledgeRig.Agent("hr--writer", KnowledgeRig.Memory("read-write"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Noted: you prefer bullet points.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "Please always use bullet points.");

        run.Status.Should().Be(RunStatus.Completed);
        var (memory, messages) = plane.MemoryWrites.Should().ContainSingle().Subject;
        memory.Should().Be("mem_notes");
        messages.Select(m => (m.Role, m.Content)).Should().Equal(("user", "Please always use bullet points."), ("assistant", "Noted: you prefer bullet points."));
        messages.Should().OnlyContain(m => m.EndUser == "user:ana" && m.Agent != null);
    }

    [Fact]
    public async Task Write_only_access_reads_nothing_and_an_outage_leaves_the_run_answering()
    {
        var plane = PlaneWithNotes();
        plane.Before = member => throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"{member}: Prism-RAG is down."));
        var agent = KnowledgeRig.Agent("hr--scribe", KnowledgeRig.Memory("write"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Done.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "Remember that I work on Fridays.");

        run.Status.Should().Be(RunStatus.Completed);
        run.Output.Should().Be("Done.");
        plane.Calls.Should().NotContain(c => c.Member == nameof(IContextPlane.SearchMemoryAsync));
        plane.Calls.Should().Contain(c => c.Member == nameof(IContextPlane.WriteMemoryAsync));
        plane.MemoryWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task A_run_without_a_user_has_no_memory()
    {
        var plane = PlaneWithNotes();
        var agent = KnowledgeRig.Agent("hr--nobody", KnowledgeRig.Memory("both"));
        await using var host = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Hello.")]);

        var run = await KnowledgeRig.AskAsync(host, agent, "Hello", user: null);

        run.Status.Should().Be(RunStatus.Completed);
        plane.Calls.Should().BeEmpty();
    }
}

/// <summary>T10.5, against Prism-RAG's own host: the context plane writes an exchange to a memory named by its name or its identifier, and searches it,
/// as Prism-RAG's memory routes have it; an agent with read-write memory runs through it.</summary>
[Collection(PrismRagCollection.Name)]
[Trait("Category", "Runtime")]
public sealed class MemoryHostTests(Prism.Studio.TestSupport.PrismRagHost host)
{
    [Fact]
    public async Task A_memory_is_written_and_searched_by_its_name_or_identifier()
    {
        var corpus = await RagCorpus.ForAsync(host);
        var ct = KnowledgeRig.Ct;
        var name = "notes" + Guid.NewGuid().ToString("N")[..6];
        var made = await RagCorpus.SendAsync(corpus.Rig, HttpMethod.Post, "rag/v1/memories", new System.Text.Json.Nodes.JsonObject { ["name"] = name }, ct);
        var id = made.GetProperty("id").GetString()!;
        var plane = corpus.Rig.Plane;

        await plane.WriteMemoryAsync(PlaneRig.Ana, "main", name, [new ContextMemoryMessage("user", "I work on Fridays.") { EndUser = "user:ana", Agent = "hr--notes", Session = "ses_1" },
            new ContextMemoryMessage("assistant", "Noted.")], ct);
        await plane.WriteMemoryAsync(PlaneRig.Ana, "main", id, [], ct);
        var found = await plane.SearchMemoryAsync(PlaneRig.Ana, "main", id, new ContextMemoryQuery("When do I work?") { TopN = 80, EndUser = "user:ana", Agent = "hr--notes" }, ct);
        found.Should().OnlyContain(i => i.Content.Length > 0);
        await FluentActions.Awaiting(async () => await plane.SearchMemoryAsync(PlaneRig.Ana, "main", "no-such-memory", new ContextMemoryQuery("x"), ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);

        var agent = KnowledgeRig.Agent("hr--notes", KnowledgeRig.Memory("read-write", memory: name));
        await using var agents = await KnowledgeRig.HostAsync(plane, [agent], [ScriptedResponse.WithText("Noted again.")]);
        var run = await KnowledgeRig.AskAsync(agents, agent, "Remember that I work on Fridays.", "user:bo");
        run.Status.Should().Be(RunStatus.Completed);
    }
}

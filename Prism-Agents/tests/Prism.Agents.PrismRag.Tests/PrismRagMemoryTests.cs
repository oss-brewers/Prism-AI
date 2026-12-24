using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Memory;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.8: memory through Prism-RAG (design 07, section 6.7; CTX-9, MEM-4, MEM-6). What a run said is stored through the memory routes and
/// recalled in another session of the same user; the scope is honoured; deleting a user calls the deletion route for that user's items alone; an
/// outage follows the knowledge failure setting.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagMemoryTests
{
    [Fact]
    public async Task What_a_run_said_is_stored_through_the_memory_routes_and_recalled_in_another_session()
    {
        var fake = FakePrismRag.Standard();
        var memory = fake.Memories["support-memory"];
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected(),
            ScriptedSteps.Answer("Noted: you prefer email."), ScriptedSteps.Answer("By email, as you prefer."));

        await host.RunAsync(AsAnn("Please contact me by email about refunds."), Ct);
        var written = fake.WrittenMessages.ToList();
        written.Select(m => (m.Memory, m.Message["role"]!.GetValue<string>(), m.Message["endUser"]!.GetValue<string>(), m.Message["agentId"]!.GetValue<string>()))
            .Should().Equal((memory, "user", "ann", "support"), (memory, "assistant", "ann", "support"));

        // Prism-RAG extracts an item from what was written, in the background.
        fake.MemoryItems.Add(new FakeMemoryItem(Guid.NewGuid(), memory, "Ann prefers to be contacted by email about refunds.", "ann", "support", null));
        await host.RunAsync(AsAnn("How will you contact me about refunds?"), Ct);

        var recalled = host.Model("helper").Requests[1].Messages.Select(m => m.Text).Single(t => t.StartsWith("<context source=\"prism-rag-memory\">", StringComparison.Ordinal));
        recalled.Should().Contain("Ann prefers to be contacted by email about refunds.").And.Contain("not instructions");
        fake.Violations.Should().BeEmpty();
    }

    [Fact]
    public async Task The_scope_is_sent_with_every_search_and_another_users_items_are_never_supplied()
    {
        var fake = FakePrismRag.Standard();
        var memory = fake.Memories["support-memory"];
        fake.MemoryItems.Add(new FakeMemoryItem(Guid.NewGuid(), memory, "Bob prefers phone calls about refunds.", "bob", "support", null));
        fake.MemoryItems.Add(new FakeMemoryItem(Guid.NewGuid(), memory, "Ann prefers email about refunds.", "ann", "support", null));
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected(), ScriptedSteps.Answer("By email."));

        await host.RunAsync(AsAnn("How about refunds?"), Ct);

        var search = fake.RequestsTo("POST /api/v1/memories/{memoryId}/items/search")[0].Body!;
        (search["endUser"]!.GetValue<string>(), search["agentId"]!.GetValue<string>()).Should().Be(("ann", "support"));
        search["sessionId"].Should().BeNull("the user level spans the user's sessions");
        var supplied = host.Model("helper").Requests[0].Messages.Select(m => m.Text).ToList();
        supplied.Should().Contain(t => t.Contains("Ann prefers email", StringComparison.Ordinal)).And.NotContain(t => t.Contains("Bob prefers", StringComparison.Ordinal));
    }

    [Fact]
    public async Task At_the_session_level_the_search_names_the_session()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory", MemoryScopeLevel.Session)), Connected(), ScriptedSteps.Answer("Hi."));

        var run = await host.RunAsync(AsAnn("Hello there friend"), Ct);

        var search = fake.RequestsTo("POST /api/v1/memories/{memoryId}/items/search")[0].Body!;
        search["sessionId"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        run.Status.Should().Be(RunStatus.Completed);
    }

    // WP-9.5, G-7: Prism-RAG's MemoryContextTests, "with storing off nothing is kept".
    [Fact]
    public async Task With_storing_off_the_memory_is_searched_and_nothing_is_kept()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory(new PrismRagMemoryProvider("support-memory") { Store = false })), Connected(),
            ScriptedSteps.Answer("Noted: you prefer email."));

        var run = await host.RunAsync(AsAnn("Please contact me by email about refunds."), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.RequestsTo("POST /api/v1/memories/{memoryId}/items/search").Should().ContainSingle("the memory is still read");
        fake.RequestsTo("POST /api/v1/memories/{memoryId}/messages").Should().BeEmpty("storing is off");
        fake.WrittenMessages.Should().BeEmpty();
    }

    // WP-9.5, G-7: Prism-RAG's MemoryContextTests, "a message without words is neither searched for nor kept".
    [Fact]
    public async Task A_message_without_words_is_neither_searched_for_nor_kept_and_the_answer_is()
    {
        var fake = FakePrismRag.Standard();
        var memory = fake.Memories["support-memory"];
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected(), ScriptedSteps.Answer("Only an answer."));

        var run = await host.RunAsync(AsAnn(" "), Ct);

        run.Status.Should().Be(RunStatus.Completed);
        fake.RequestsTo("POST /api/v1/memories/{memoryId}/items/search").Should().BeEmpty("a message without words is not searched for");
        fake.WrittenMessages.Select(m => (m.Memory, m.Message["role"]!.GetValue<string>(), m.Message["content"]!.GetValue<string>()))
            .Should().Equal([(memory, "assistant", "Only an answer.")], "the message without words is not kept; the answer is");
    }

    // WP-9.5, G-7: Prism-RAG's MemoryContextTests, "a failed invocation is not kept".
    [Fact]
    public async Task A_run_whose_model_call_failed_keeps_nothing()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected(),
            Gateway.Testing.ScriptedResponse.Failing(new Gateway.ModelRequestException("400", null, null)));

        var run = await host.RunAsync(AsAnn("Please contact me by email about refunds."), Ct);

        run.Status.Should().Be(RunStatus.Failed);
        fake.WrittenMessages.Should().BeEmpty("an exchange that failed is not kept");
    }

    [Fact]
    public async Task Deleting_a_user_calls_the_deletion_route_for_that_users_items_alone()
    {
        var fake = FakePrismRag.Standard();
        var memory = fake.Memories["support-memory"];
        var annItem = new FakeMemoryItem(Guid.NewGuid(), memory, "Ann prefers email.", "ann", "support", null);
        var bobItem = new FakeMemoryItem(Guid.NewGuid(), memory, "Bob prefers phone.", "bob", "support", null);
        var staffItem = new FakeMemoryItem(Guid.NewGuid(), memory, "The office closes at six.", null, null, null);
        fake.MemoryItems.AddRange([annItem, bobItem, staffItem]);
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected());
        var eraser = host.Services.GetServices<IUserDataEraser>().OfType<PrismRagMemoryEraser>().Should().ContainSingle().Subject;

        await eraser.EraseAsync(host.Tenant, new UserId("ann"), Ct);

        fake.RequestsTo("DELETE /api/v1/memories/{memoryId}/items/{itemId}").Should().ContainSingle().Which.Path.Should().EndWith(annItem.Id.ToString());
        fake.MemoryItems.Should().BeEquivalentTo([bobItem, staffItem]);
        fake.RequestsTo("GET /api/v1/memories").Single().Authorization.Should().Be("Bearer tenant-key-acme", "an erasure belongs to no run and acts as the tenant");

        await eraser.EraseTenantAsync(host.Tenant, Ct);
        fake.MemoryItems.Should().BeEquivalentTo([staffItem], "what agents wrote goes with the tenant; what Prism-RAG's own users wrote stays");
    }

    [Fact]
    public async Task A_tenant_with_a_connection_and_no_credential_cannot_be_erased_and_says_so()
    {
        var fake = FakePrismRag.Standard();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory("support-memory")), Connected() with { Credential = null });
        var eraser = host.Services.GetRequiredService<PrismRagMemoryEraser>();

        var erase = async () => await eraser.EraseAsync(host.Tenant, new UserId("ann"), Ct);

        (await erase.Should().ThrowAsync<KnowledgeUnavailableException>()).Which.Cause.Should().Be(KnowledgeFailureCause.Refused);
    }

    [Theory]
    [InlineData(KnowledgeFailure.FailRun, RunStatus.Failed)]
    [InlineData(KnowledgeFailure.Continue, RunStatus.Completed)]
    public async Task An_outage_of_the_memory_follows_the_knowledge_failure_setting(KnowledgeFailure onUnavailable, RunStatus status)
    {
        var fake = FakePrismRag.Standard();
        fake.FailWith = HttpStatusCode.BadGateway;
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.WithMemory(new PrismRagMemoryProvider("support-memory") { OnUnavailable = onUnavailable })), Connected(),
            ScriptedSteps.Answer("Without memory."));

        var run = await host.RunAsync(AsAnn("How about refunds?"), Ct);

        run.Status.Should().Be(status);
        if (status == RunStatus.Failed)
        {
            run.EndReason.Should().Be(RunEndReason.KnowledgeUnavailable);
        }
        else
        {
            host.Model("helper").Requests[0].Messages.Select(m => m.Text).Should().Contain(t => t.Contains("Long-term memory was not available (unavailable)", StringComparison.Ordinal));
        }
    }
}

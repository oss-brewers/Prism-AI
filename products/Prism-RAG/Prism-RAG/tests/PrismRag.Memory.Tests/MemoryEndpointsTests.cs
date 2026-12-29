using System.Net;
using System.Text.Json;
using PrismRag.Memory.Contracts;
using PrismRag.Testing.Models;

namespace PrismRag.Memory.Tests;

/// <summary>The memory routes (FR-MEM-001, FR-MEM-003, FR-MEM-006, FR-MEM-008) and who may use them (FR-ID-020).</summary>
[Trait("Category", "Component")]
public sealed class MemoryEndpointsTests(MemoryApiHost host) : IClassFixture<MemoryApiHost>
{
    private static JsonElement Find(JsonElement list, string id) => list.EnumerateArray().FirstOrDefault(memory => memory.GetProperty("id").GetString() == id);

    private static async Task<string> CreateAsync(Client.PrismRagClient client, object request)
    {
        var (status, body) = await MemoryApiHost.SendAsync(client, HttpMethod.Post, "api/v1/memories", request);
        status.Should().Be(HttpStatusCode.Created, body.ToString());
        return body.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task A_memory__is_created_with_its_defaults__read__listed__changed__fixed_once_written__and_deleted()
    {
        using var owner = await host.OwnerAsync();

        var (created, memory) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/memories", new { name = "Preferences", description = "What users like.", sharingScope = "workspace" });
        var id = memory.GetProperty("id").GetString()!;
        var (read, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}");
        var (_, list) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/memories");
        var (changed, renamed) = await MemoryApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/memories/{id}", new { name = "Tastes", types = new[] { "raw" }, sharingScope = "workspace" });

        created.Should().Be(HttpStatusCode.Created, memory.ToString());
        memory.GetProperty("types").EnumerateArray().Select(type => type.GetString()).Should().Equal("raw", "semantic");
        memory.GetProperty("embeddingModel").GetString().Should().Be(MemoryApiHost.EmbeddingModel, "the workspace's default embedding model");
        memory.GetProperty("sizeLimitBytes").GetInt64().Should().Be(5 * 1024 * 1024);
        memory.GetProperty("isolation").GetString().Should().Be("shared");
        memory.GetProperty("forgettingPolicy").GetString().Should().Be("fifo");
        memory.GetProperty("locked").GetBoolean().Should().BeFalse();
        memory.GetProperty("extractionTemplate").GetString().Should().Be("builtin/memory-items@1", "a memory extracts with the built-in template unless it names one (C7.1)");
        read.Should().Be(HttpStatusCode.OK);
        Find(list, id).GetProperty("name").GetString().Should().Be("Preferences");
        changed.Should().Be(HttpStatusCode.OK, renamed.ToString());
        renamed.GetProperty("types").GetArrayLength().Should().Be(1, "a memory that keeps only raw messages asks no model to extract");

        var (accepted, receipt) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/messages", new { messages = new[] { new { role = "user", content = "I prefer green tea.", endUser = "dana" } } });
        var (locked, conflict) = await MemoryApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/memories/{id}", new { name = "Tastes", types = new[] { "raw", "semantic" }, sharingScope = "workspace" });
        var (rechatted, chat) = await MemoryApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/memories/{id}", new { name = "Tastes", types = new[] { "raw" }, chatModel = MemoryApiHost.ChatModel, sharingScope = "workspace" });
        var (_, messages) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/messages");

        accepted.Should().Be(HttpStatusCode.Accepted, receipt.ToString());
        receipt.GetProperty("messages").GetArrayLength().Should().Be(1);
        locked.Should().Be(HttpStatusCode.Conflict);
        conflict.GetProperty("code").GetString().Should().Be(MemoryErrors.ConfigLocked);
        rechatted.Should().Be(HttpStatusCode.OK, chat.ToString());
        chat.GetProperty("chatModel").GetString().Should().Be(MemoryApiHost.ChatModel);
        chat.GetProperty("locked").GetBoolean().Should().BeTrue();
        chat.GetProperty("messages").GetInt64().Should().Be(1);
        var message = messages.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        (message.GetProperty("role").GetString(), message.GetProperty("content").GetString(), message.GetProperty("endUser").GetString(), message.GetProperty("seq").GetInt64()).Should().Be(("user", "I prefer green tea.", "dana", 1));

        var (deleted, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/memories/{id}");
        var (gone, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}");
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Items__are_extracted_in_the_background__listed__searched__edited__forgotten__traced_to_their_source__and_deleted()
    {
        using var owner = await host.OwnerAsync();
        var id = await CreateAsync(owner, new { name = "Items" });
        host.Script.Chats.Enqueue(new ScriptedChatClient().Reply("""{"items":[{"content":"Dana prefers green tea.","sources":[1],"at":null,"validFrom":null,"validTo":null}]}"""));

        var (accepted, receipt) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/messages", new { messages = new[] { new { role = "user", content = "I'm Dana and I prefer green tea.", endUser = "dana", sessionId = "s1" } } });
        var items = await MemoryApiHost.WaitForAsync(owner, $"api/v1/memories/{id}/items", body => body.GetProperty("items").GetArrayLength() == 1, "the extraction");
        var item = items.GetProperty("items")[0];
        var itemId = item.GetProperty("id").GetString();

        accepted.Should().Be(HttpStatusCode.Accepted);
        (item.GetProperty("type").GetString(), item.GetProperty("content").GetString(), item.GetProperty("endUser").GetString(), item.GetProperty("sessionId").GetString()).Should().Be(("semantic", "Dana prefers green tea.", "dana", "s1"));
        item.GetProperty("sourceMessageIds")[0].GetString().Should().Be(receipt.GetProperty("messages")[0].GetString());

        var (_, found) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/search", new { query = "green tea", types = new[] { "semantic" } });
        var (edited, edit) = await MemoryApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/memories/{id}/items/{itemId}", new { content = "Dana prefers jasmine tea." });
        var (_, refound) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/search", new { query = "jasmine", types = new[] { "semantic" } });
        var (_, raw) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/search", new { query = "green tea", types = new[] { "raw" }, endUser = "dana" });
        var (_, source) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/items/{itemId}/source");

        found.EnumerateArray().Should().ContainSingle().Which.GetProperty("score").GetDouble().Should().BeGreaterThan(0);
        edited.Should().Be(HttpStatusCode.OK, edit.ToString());
        refound.EnumerateArray().Should().ContainSingle().Which.GetProperty("content").GetString().Should().Be("Dana prefers jasmine tea.");
        raw.EnumerateArray().Should().ContainSingle().Which.GetProperty("type").GetString().Should().Be("raw");
        source.GetProperty("messages")[0].GetProperty("content").GetString().Should().Be("I'm Dana and I prefer green tea.");
        source.GetProperty("missing").GetInt32().Should().Be(0);

        var (forgot, forgotten) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/{itemId}/forget");
        var (_, afterForgetting) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/search", new { query = "jasmine", types = new[] { "semantic" } });
        var (_, forgottenList) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/items?forgotten=true");
        var (_, kept) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/items?forgotten=false&type=semantic");
        var (deleted, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/memories/{id}/items/{itemId}");
        var (gone, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/items/{itemId}/source");

        forgot.Should().Be(HttpStatusCode.OK);
        forgotten.GetProperty("forgotten").GetBoolean().Should().BeTrue();
        afterForgetting.GetArrayLength().Should().Be(0);
        forgottenList.GetProperty("items").GetArrayLength().Should().Be(1);
        kept.GetProperty("items").GetArrayLength().Should().Be(0);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Requests_out_of_range__are_answered_with_the_field_at_fault()
    {
        using var owner = await host.OwnerAsync();
        var id = await CreateAsync(owner, new { name = "Checks" });

        var (withoutRaw, problem) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/memories", new { name = "No raw", types = new[] { "semantic" } });
        var (badModel, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/memories", new { name = "Bad", embeddingModel = "nonsense" });
        var (noMessages, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/messages", new { messages = Array.Empty<object>() });
        var (badRole, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/messages", new { messages = new[] { new { role = "system", content = "x" } } });
        var (badType, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{id}/items?type=raw");
        var (blank, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/memories/{id}/items/search", new { query = " " });
        var (missing, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/memories/{Guid.Empty}");
        var (missingItem, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/memories/{id}/items/{Guid.Empty}", new { forgotten = true });
        var (longItem, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Patch, $"api/v1/memories/{id}/items/{Guid.Empty}", new { content = new string('x', 4001) });

        withoutRaw.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errors").TryGetProperty("types", out _).Should().BeTrue(problem.ToString());
        badModel.Should().Be(HttpStatusCode.BadRequest);
        noMessages.Should().Be(HttpStatusCode.BadRequest);
        badRole.Should().Be(HttpStatusCode.BadRequest);
        badType.Should().Be(HttpStatusCode.BadRequest);
        blank.Should().Be(HttpStatusCode.BadRequest);
        missing.Should().Be(HttpStatusCode.NotFound);
        missingItem.Should().Be(HttpStatusCode.NotFound);
        longItem.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_viewer_reads_and_searches_a_shared_memory__but_neither_writes_to_it_nor_changes_it__nor_sees_a_private_one()
    {
        using var owner = await host.OwnerAsync();
        using var viewer = await host.MemberAsync("viewer");
        var shared = await CreateAsync(owner, new { name = "Shared", sharingScope = "workspace" });
        var hidden = await CreateAsync(owner, new { name = "Hidden" });

        var (read, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/memories/{shared}");
        var (_, list) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Get, "api/v1/memories");
        var (searched, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Post, $"api/v1/memories/{shared}/items/search", new { query = "tea" });
        var (wrote, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Post, $"api/v1/memories/{shared}/messages", new { messages = new[] { new { role = "user", content = "x" } } });
        var (changed, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Put, $"api/v1/memories/{shared}", new { name = "Mine", sharingScope = "workspace" });
        var (deleted, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Delete, $"api/v1/memories/{shared}");
        var (forgot, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Post, $"api/v1/memories/{shared}/items/{Guid.Empty}/forget");
        var (secret, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Get, $"api/v1/memories/{hidden}");
        var (created, _) = await MemoryApiHost.SendAsync(viewer, HttpMethod.Post, "api/v1/memories", new { name = "Viewer's" });

        read.Should().Be(HttpStatusCode.OK);
        Find(list, shared).ValueKind.Should().Be(JsonValueKind.Object);
        Find(list, hidden).ValueKind.Should().Be(JsonValueKind.Undefined);
        searched.Should().Be(HttpStatusCode.OK);
        wrote.Should().Be(HttpStatusCode.Forbidden);
        changed.Should().Be(HttpStatusCode.Forbidden);
        deleted.Should().Be(HttpStatusCode.Forbidden);
        forgot.Should().Be(HttpStatusCode.Forbidden);
        secret.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        created.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_editor_changes_and_writes_to_a_shared_memory__but_neither_deletes_it_nor_changes_its_sharing()
    {
        using var owner = await host.OwnerAsync();
        using var editor = await host.MemberAsync("editor");
        var shared = await CreateAsync(owner, new { name = "Team", sharingScope = "workspace", types = new[] { "raw" } });

        var (changed, body) = await MemoryApiHost.SendAsync(editor, HttpMethod.Put, $"api/v1/memories/{shared}", new { name = "Team notes", sharingScope = "workspace", types = new[] { "raw" } });
        var (wrote, _) = await MemoryApiHost.SendAsync(editor, HttpMethod.Post, $"api/v1/memories/{shared}/messages", new { messages = new[] { new { role = "assistant", content = "Stand-up is at nine." } } });
        var (unshared, _) = await MemoryApiHost.SendAsync(editor, HttpMethod.Put, $"api/v1/memories/{shared}", new { name = "Team notes", sharingScope = "private", types = new[] { "raw" } });
        var (deleted, _) = await MemoryApiHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/memories/{shared}");
        var (ownerDeleted, _) = await MemoryApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/memories/{shared}");

        changed.Should().Be(HttpStatusCode.OK, body.ToString());
        wrote.Should().Be(HttpStatusCode.Accepted);
        unshared.Should().Be(HttpStatusCode.Forbidden);
        deleted.Should().Be(HttpStatusCode.Forbidden);
        ownerDeleted.Should().Be(HttpStatusCode.NoContent);
    }
}

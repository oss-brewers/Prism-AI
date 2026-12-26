using PrismRag.Abstractions.Operations;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Tests;

/// <summary>
/// What the module does for the data lifecycle: the retention of conversations (FR-ADM-012) and of deleted assistants
/// (design document 02, section 11), the assistants and conversations of a workspace export (NFR-PRIV-004), and the
/// removal of a deleted user's chat (FR-ID-042).
/// </summary>
[Trait("Category", "Component")]
[Collection(ConversationsDatabaseCollection.Name)]
public sealed class ConversationDataLifecycleTests(ConversationsHost fixture) : IClassFixture<ConversationsHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Team => WorkspaceId.Parse(fixture.Team);

    [Fact]
    public async Task Retention__removes_the_conversations_whose_last_message_or_start_is_before_the_cutoff__and_no_other()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor);
        var old = await ConversationSeeds.ConversationAsync(editor, assistant, "Old");
        var recent = await ConversationSeeds.ConversationAsync(editor, assistant, "Recent");
        var quiet = await ConversationSeeds.ConversationAsync(editor, assistant, "Quiet");
        var now = TimeProvider.System.GetUtcNow();
        await ConversationSeeds.ExchangeAsync(fixture, user, old, "Long ago?", "Yes.", now.AddDays(-100));
        await ConversationSeeds.ExchangeAsync(fixture, user, recent, "Lately?", "Yes.", now.AddDays(-40));
        var cutoff = await InTeamAsync(context => context.Conversations.Where(conversation => conversation.Id == ConversationId.Parse(recent)).Select(conversation => conversation.LastMessageAt!.Value).SingleAsync(Cancellation));
        var purger = Purger("conversations");

        var workspaces = await purger.WorkspacesWithDataBeforeAsync(cutoff, Cancellation);
        var removed = await InTeamAsync(_ => purger.PurgeAsync(Team, cutoff, Cancellation));

        purger.Category.Should().Be(RetentionCategory.Conversations);
        workspaces.Should().Contain(Team);
        removed.Should().Be(1, "a conversation whose last message is the cutoff itself stays, and one with no message counts from its start");
        (await StatusAsync(editor, assistant, old)).Should().Be(HttpStatusCode.NotFound);
        (await StatusAsync(editor, assistant, recent)).Should().Be(HttpStatusCode.OK);
        (await StatusAsync(editor, assistant, quiet)).Should().Be(HttpStatusCode.OK);
        await InTeamAsync(_ => purger.PurgeAsync(Team, now.AddMinutes(1), Cancellation));
        (await StatusAsync(editor, assistant, quiet)).Should().Be(HttpStatusCode.NotFound, "once its start is before the cutoff, a conversation without messages goes too");
    }

    [Fact]
    public async Task Deleted_assistants__are_removed_for_good_once_deleted_before_the_cutoff__live_ones_never()
    {
        using var editor = await fixture.MemberAsync("editor");
        var deleted = await ConversationSeeds.AssistantAsync(editor, "Deleted");
        var live = await ConversationSeeds.AssistantAsync(editor, "Live");
        (await ConversationsHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/assistants/{deleted}")).Status.Should().Be(HttpStatusCode.NoContent);
        var deletedAt = await InTeamAsync(context => context.Assistants.Where(assistant => assistant.Id == AssistantId.Parse(deleted)).Select(assistant => assistant.DeletedAt!.Value).SingleAsync(Cancellation));
        var purger = Purger("conversations.deleted_assistants");

        var workspaces = await purger.WorkspacesWithDataBeforeAsync(deletedAt, Cancellation);
        await InTeamAsync(_ => purger.PurgeAsync(Team, deletedAt, Cancellation));
        var heldAtTheCutoff = await HeldAsync(deleted);
        var after = await InTeamAsync(_ => purger.PurgeAsync(Team, deletedAt.AddDays(1), Cancellation));

        purger.Category.Should().Be(RetentionCategory.SoftDeleted);
        workspaces.Should().Contain(Team);
        heldAtTheCutoff.Should().BeTrue("an assistant deleted at the cutoff itself stays");
        after.Should().BePositive();
        (await HeldAsync(deleted)).Should().BeFalse();
        (await HeldAsync(live)).Should().BeTrue();
    }

    private Task<bool> HeldAsync(string assistant) =>
        InTeamAsync(context => context.Assistants.AnyAsync(found => found.Id == AssistantId.Parse(assistant), Cancellation));

    [Fact]
    public async Task The_export__holds_the_live_assistants__and_each_of_their_conversations_with_its_messages_in_order()
    {
        using var editor = await fixture.MemberAsync("editor");
        var user = await ConversationSeeds.UserIdAsync(editor);
        var assistant = await ConversationSeeds.AssistantAsync(editor, "Exported");
        var gone = await ConversationSeeds.AssistantAsync(editor, "Gone");
        var conversation = await ConversationSeeds.ConversationAsync(editor, assistant, "Kept");
        var hidden = await ConversationSeeds.ConversationAsync(editor, gone, "Hidden");
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "First?", "One.", TimeProvider.System.GetUtcNow().AddMinutes(-5));
        await ConversationSeeds.ExchangeAsync(fixture, user, conversation, "Second?", "Two.", TimeProvider.System.GetUtcNow().AddMinutes(-4));
        await ConversationsHost.SendAsync(editor, HttpMethod.Delete, $"api/v1/assistants/{gone}");
        var writer = new Writer();

        var items = await InTeamAsync(async context =>
        {
            var contributor = new ConversationExportContributor(context);
            contributor.Section.Should().Be("assistants");
            return await contributor.ExportAsync(Team, writer, Cancellation);
        });

        var assistants = writer.Files["assistants/assistants.json"].EnumerateArray().Select(item => item.GetProperty("name").GetString()).ToList();
        assistants.Should().Contain("Exported").And.NotContain("Gone");
        writer.Files.Keys.Should().Contain($"conversations/{conversation}.json").And.NotContain($"conversations/{hidden}.json");
        items.Should().Be(writer.Files.Count - 1 + assistants.Count, "each assistant and each conversation counts once");
        var exported = writer.Files[$"conversations/{conversation}.json"];
        exported.GetProperty("conversation").GetProperty("title").GetString().Should().Be("Kept");
        exported.GetProperty("ownerUserId").GetString().Should().Be(user.ToString());
        exported.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("content").GetString()).Should().Equal("First?", "One.", "Second?", "Two.");
    }

    [Fact]
    public async Task A_deleted_user__loses_their_conversations_and_assistants__others_keep_theirs__and_a_repeat_finds_nothing()
    {
        using var leaving = await fixture.MemberAsync("editor");
        using var staying = await fixture.MemberAsync("editor");
        var leaver = await ConversationSeeds.UserIdAsync(leaving);
        var theirs = await ConversationSeeds.AssistantAsync(leaving, "Leaver's");
        var theirConversation = await ConversationSeeds.ConversationAsync(leaving, theirs);
        var kept = await ConversationSeeds.AssistantAsync(staying, "Stayer's");
        var keptConversation = await ConversationSeeds.ConversationAsync(staying, kept);
        var handler = new DeletedUserChats(fixture.Host.App.Services.GetRequiredService<IServiceScopeFactory>(), fixture.Host.App.Services.GetRequiredService<SystemScope>());
        var context = new IntegrationEventContext("user-deleted", TimeProvider.System.GetUtcNow(), null);

        var first = await handler.HandleAsync(new UserDeleted(leaver), context, Cancellation);
        var again = await handler.HandleAsync(new UserDeleted(leaver), context, Cancellation);

        first.IsSuccess.Should().BeTrue();
        again.IsSuccess.Should().BeTrue();
        (await InTeamAsync(db => db.Assistants.CountAsync(assistant => assistant.Id == AssistantId.Parse(theirs), Cancellation))).Should().Be(0);
        (await InTeamAsync(db => db.Conversations.CountAsync(conversation => conversation.Id == ConversationId.Parse(theirConversation), Cancellation))).Should().Be(0);
        (await StatusAsync(staying, kept, keptConversation)).Should().Be(HttpStatusCode.OK);
    }

    private IRetentionPurger Purger(string name) =>
        fixture.Host.App.Services.GetServices<IRetentionPurger>().Single(purger => purger.Name == name);

    private async Task<T> InTeamAsync<T>(Func<ConversationsDbContext, Task<T>> work)
    {
        using var acting = WorkspaceScope.Begin(Team);
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ConversationsDbContext>());
    }

    private static async Task<HttpStatusCode> StatusAsync(Client.PrismRagClient client, string assistant, string conversation) =>
        (await ConversationsHost.SendAsync(client, HttpMethod.Get, ConversationSeeds.Path(assistant, conversation))).Status;

    // The files of an export, each written as JSON.
    private sealed class Writer : IWorkspaceExportWriter
    {
        private static readonly JsonSerializerOptions _web = new(JsonSerializerDefaults.Web);

        public Dictionary<string, JsonElement> Files { get; } = new(StringComparer.Ordinal);

        public Task WriteJsonAsync(string path, object value, CancellationToken cancellationToken)
        {
            Files[path] = JsonSerializer.SerializeToElement(value, _web);
            return Task.CompletedTask;
        }

        public Task WriteJsonLinesAsync(string path, IAsyncEnumerable<object> values, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task WriteFileAsync(string path, Stream content, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

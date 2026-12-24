using AwesomeAssertions;
using Microsoft.Extensions.AI;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="ISessionStore"/> (design 03, section 6): sessions are created once, messages come back in order and
/// keep it under contention, the append is conditional, listing is paged and stable, a message keeps its format and every content type, a
/// session keeps its expiry, and a deleted session takes its runs with it.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class SessionStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A session is created once and read back.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_session_is_created_once_and_read_back()
    {
        var stores = await StoresAsync();
        var id = NewSessionId();
        var created = await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "support", CreatedAt = Next() }, Ct);
        var again = await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "billing", CreatedAt = Next() }, Ct);
        again.Should().BeEquivalentTo(created);
        (created.Tenant, created.EntryAgent, created.ActiveAgent, created.NextSeq).Should().Be((Tenants.First, "support", "support", 0L));
        (await stores.Sessions.GetAsync(Tenants.First, id, Ct)).Should().BeEquivalentTo(created);
    }

    /// <summary>A read with another tenant's identifier finds nothing, and the same identifier in another tenant is another session.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_read_with_another_tenants_identifier_finds_nothing()
    {
        var stores = await StoresAsync();
        var id = NewSessionId();
        await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "support", CreatedAt = Next() }, Ct);
        await stores.Sessions.AppendAsync(Tenants.First, id, 0, [Message("user", "secret", Next())], Ct);
        (await stores.Sessions.GetAsync(Tenants.Second, id, Ct)).Should().BeNull();
        (await stores.Sessions.ReadMessagesAsync(Tenants.Second, id, MessageRange.All, Ct).ToListAsync(Ct)).Should().BeEmpty();
        (await stores.Sessions.ListAsync(Tenants.Second, new SessionQuery(), Ct)).Items.Should().BeEmpty();
        var theirs = await stores.Sessions.GetOrCreateAsync(Tenants.Second, id, new NewSession { EntryAgent = "billing", CreatedAt = Next() }, Ct);
        (theirs.Tenant, theirs.EntryAgent, theirs.NextSeq).Should().Be((Tenants.Second, "billing", 0L));
    }

    /// <summary>An append is conditional on the session's next sequence.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task An_append_is_conditional_on_the_next_sequence()
    {
        var stores = await StoresAsync();
        var id = await NewSessionAsync(stores);
        (await stores.Sessions.AppendAsync(Tenants.First, id, 0, [Message("user", "one", Next()), Message("assistant", "two", Next())], Ct)).Should().Be(new SessionAppendResult(true, 2));
        (await stores.Sessions.AppendAsync(Tenants.First, id, 0, [Message("user", "stale", Next())], Ct)).Should().Be(new SessionAppendResult(false, 2));
        (await stores.Sessions.AppendAsync(Tenants.First, id, 2, [Message("user", "three", Next())], Ct)).Should().Be(new SessionAppendResult(true, 3));
        var messages = await stores.Sessions.ReadMessagesAsync(Tenants.First, id, MessageRange.All, Ct).ToListAsync(Ct);
        messages.Select(m => m.Content.GetProperty("text").GetString()).Should().Equal("one", "two", "three");
        messages.Should().OnlyContain(m => m.ContentSha256.Length == 64 && m.Tenant == Tenants.First);
    }

    /// <summary>Messages are returned in order, within a range.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Messages_are_returned_in_order_within_a_range()
    {
        var stores = await StoresAsync();
        var id = await NewSessionAsync(stores);
        await stores.Sessions.AppendAsync(Tenants.First, id, 0, [.. Enumerable.Range(0, 6).Select(i => Message("user", $"m{i}", Next(), ordinal: i))], Ct);
        var middle = await stores.Sessions.ReadMessagesAsync(Tenants.First, id, new MessageRange { FromSeq = 2, ToSeq = 5 }, Ct).ToListAsync(Ct);
        middle.Select(m => m.Seq).Should().Equal(2L, 3L, 4L);
        var tail = await stores.Sessions.ReadMessagesAsync(Tenants.First, id, new MessageRange { FromSeq = 4 }, Ct).ToListAsync(Ct);
        tail.Select(m => m.Content.GetProperty("text").GetString()).Should().Equal("m4", "m5");
    }

    /// <summary>The append keeps order under contention: every writer's messages are contiguous, and the sequence has no gap.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task The_append_keeps_order_under_contention()
    {
        var stores = await StoresAsync();
        var id = await NewSessionAsync(stores);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(writer => Task.Run(async () =>
        {
            for (var batch = 0; batch < 5; batch++)
            {
                var next = (await stores.Sessions.GetAsync(Tenants.First, id, Ct))!.NextSeq;
                while (true)
                {
                    var result = await stores.Sessions.AppendAsync(Tenants.First, id, next,
                        [Message("user", $"{writer}:{batch}:a", Next()), Message("assistant", $"{writer}:{batch}:b", Next())], Ct);
                    if (result.Appended)
                    {
                        break;
                    }

                    next = result.NextSeq;
                }
            }
        }, Ct)));
        var messages = await stores.Sessions.ReadMessagesAsync(Tenants.First, id, MessageRange.All, Ct).ToListAsync(Ct);
        messages.Select(m => m.Seq).Should().Equal(Enumerable.Range(0, 80).Select(i => (long)i));
        var texts = messages.Select(m => m.Content.GetProperty("text").GetString()!).ToList();
        for (var i = 0; i < texts.Count; i += 2)
        {
            texts[i + 1].Should().Be(texts[i][..^1] + "b", "a batch is appended whole and in its order");
        }

        texts.Distinct().Should().HaveCount(80);
    }

    /// <summary>Listing is paged newest first, and stable while sessions are added.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Listing_is_paged_and_stable()
    {
        var stores = await StoresAsync();
        var ids = new List<SessionId>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await NewSessionAsync(stores));
        }

        ids.Reverse();
        var first = await stores.Sessions.ListAsync(Tenants.First, new SessionQuery { Limit = 2 }, Ct);
        await NewSessionAsync(stores);
        var second = await stores.Sessions.ListAsync(Tenants.First, new SessionQuery { Limit = 2, Cursor = first.NextCursor }, Ct);
        var third = await stores.Sessions.ListAsync(Tenants.First, new SessionQuery { Limit = 2, Cursor = second.NextCursor }, Ct);
        first.Items.Concat(second.Items).Concat(third.Items).Select(s => s.Id).Should().Equal(ids);
        third.NextCursor.Should().BeNull();
    }

    /// <summary>Deleting a session removes its messages, its runs and their journals.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Deleting_a_session_removes_its_messages_runs_and_journals()
    {
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [], Ct);
        await stores.Sessions.DeleteAsync(Tenants.Second, run.Session, Ct);
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct)).Should().NotBeNull("a delete with another tenant's identifier removes nothing");
        await stores.Sessions.DeleteAsync(Tenants.First, run.Session, Ct);
        (await stores.Sessions.GetAsync(Tenants.First, run.Session, Ct)).Should().BeNull();
        (await stores.Sessions.ReadMessagesAsync(Tenants.First, run.Session, MessageRange.All, Ct).ToListAsync(Ct)).Should().BeEmpty();
        (await stores.Runs.GetAsync(Tenants.First, run.Id, Ct)).Should().BeNull();
        (await stores.Journal.ReadAsync(Tenants.First, run.Id, 0, Ct)).Step.Should().BeNull();
    }

    /// <summary>A message keeps the codec's format version, and every content type the runtime produces survives the store (WP-5.1).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_message_keeps_its_format_version_and_every_content_type()
    {
        var stores = await StoresAsync();
        var id = await NewSessionAsync(stores);
        var message = new ChatMessage(ChatRole.Assistant,
        [
            new TextContent("Order 42 shipped."),
            new TextReasoningContent("The order table says so.") { ProtectedData = "opaque-signature" },
            new FunctionCallContent("c1", "find_order", new Dictionary<string, object?> { ["number"] = "42" }),
            new FunctionResultContent("c1", "shipped on Monday"),
            new DataContent(new byte[] { 1, 2, 3 }, "image/png"),
            new UriContent(new Uri("https://example.com/receipt.pdf"), "application/pdf"),
            new UsageContent(new UsageDetails { InputTokenCount = 12, OutputTokenCount = 3 }),
        ])
        { AuthorName = "support" };
        await stores.Sessions.AppendAsync(Tenants.First, id, 0, [NewMessage.From(message, Next())], Ct);

        var stored = (await stores.Sessions.ReadMessagesAsync(Tenants.First, id, MessageRange.All, Ct).ToListAsync(Ct)).Should().ContainSingle().Subject;
        SessionMessageCodec.FormatVersionOf(stored.Content).Should().Be(SessionMessageCodec.CurrentFormatVersion);
        var read = stored.ToChatMessage();
        (read.Role, read.AuthorName, stored.AuthorAgent).Should().Be((ChatRole.Assistant, "support", "support"));
        read.Contents.Select(c => c.GetType()).Should().Equal(message.Contents.Select(c => c.GetType()));
        read.Contents.OfType<TextReasoningContent>().Single().ProtectedData.Should().Be("opaque-signature");
        read.Contents.OfType<FunctionCallContent>().Single().Arguments!["number"]!.ToString().Should().Be("42");
        read.Contents.OfType<DataContent>().Single().Data.ToArray().Should().Equal(1, 2, 3);
        read.Contents.OfType<UriContent>().Single().Uri.Should().Be(new Uri("https://example.com/receipt.pdf"));
        read.Contents.OfType<UsageContent>().Single().Details.InputTokenCount.Should().Be(12);
    }

    /// <summary>A session's expiry is kept, and a second creation does not change it (WP-5.1).</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_sessions_expiry_is_kept()
    {
        var stores = await StoresAsync();
        var id = NewSessionId();
        var created = Next();
        var expires = created.AddDays(30);
        var session = await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "support", CreatedAt = created, ExpiresAt = expires }, Ct);
        var again = await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "support", CreatedAt = Next(), ExpiresAt = expires.AddDays(1) }, Ct);

        (session.ExpiresAt, again.ExpiresAt, (await stores.Sessions.GetAsync(Tenants.First, id, Ct))!.ExpiresAt).Should().Be((expires, expires, expires));
        var forever = await stores.Sessions.GetOrCreateAsync(Tenants.First, NewSessionId(), new NewSession { EntryAgent = "support", CreatedAt = Next() }, Ct);
        forever.ExpiresAt.Should().BeNull();
    }

    private static SessionId NewSessionId() => new(Guid.NewGuid().ToString("N"));

    private async Task<SessionId> NewSessionAsync(StoreSet stores)
    {
        var id = NewSessionId();
        await stores.Sessions.GetOrCreateAsync(Tenants.First, id, new NewSession { EntryAgent = "support", CreatedAt = Next() }, Ct);
        return id;
    }
}

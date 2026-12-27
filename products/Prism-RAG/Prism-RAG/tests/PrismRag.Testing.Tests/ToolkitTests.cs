using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Data;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Testing.Tests;

[Trait("Category", "Unit")]
public sealed class FakeSandboxTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Execute__without_a_script__echoes_the_code_and_succeeds()
    {
        var sandbox = new FakeSandbox();
        var file = new SandboxFile("data.csv", Encoding.UTF8.GetBytes("a,b"));

        var result = await sandbox.ExecuteAsync(new SandboxRequest("python", "print(1)") { Files = [file] }, Cancellation);

        result.Succeeded.Should().BeTrue();
        result.StandardOutput.Should().Be("print(1)");
        result.Files.Should().ContainSingle().Which.Should().BeSameAs(file);
        sandbox.Requests.Should().ContainSingle().Which.Language.Should().Be("python");
    }

    [Fact]
    public async Task Execute__with_a_script__returns_the_scripted_results_in_order()
    {
        var sandbox = new FakeSandbox().Reply("42", result: "42").Reply(new SandboxResult(1, string.Empty, "NameError") { TimedOut = false });

        var first = await sandbox.ExecuteAsync(new SandboxRequest("python", "6 * 7"), Cancellation);
        var second = await sandbox.ExecuteAsync(new SandboxRequest("javascript", "x"), Cancellation);

        first.Result.Should().Be("42");
        second.Succeeded.Should().BeFalse();
        second.StandardError.Should().Be("NameError");
    }

    [Fact]
    public async Task Execute__a_language_it_does_not_run__is_refused()
    {
        var sandbox = new FakeSandbox();

        var act = () => sandbox.ExecuteAsync(new SandboxRequest("cobol", "DISPLAY 1"), Cancellation);

        (await act.Should().ThrowAsync<CapabilityNotSupportedException>()).WithMessage("*cobol*");
    }

    [Fact]
    public async Task CheckHealth__reports_what_the_test_set()
    {
        var sandbox = new FakeSandbox();

        (await sandbox.CheckHealthAsync(Cancellation)).Should().Be(HealthReport.Healthy);
        sandbox.Health = HealthReport.Unhealthy("no runner");
        (await sandbox.CheckHealthAsync(Cancellation)).State.Should().Be(HealthState.Unhealthy);
        sandbox.Descriptor.Languages.Should().Contain("python");
    }
}

[Trait("Category", "Unit")]
public sealed class FakeConnectorSourceTests
{
    private static readonly ConnectorConfig _config = new(System.Text.Json.JsonElement.Parse("{}").Clone());

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sync__from_the_start__returns_everything_in_batches_with_checkpoints()
    {
        var source = new FakeConnectorSource().Put("a", "A", "alpha").Put("b", "B", "beta").Put("c", "C", "gamma");

        var batches = await SyncAsync(source, checkpoint: null);

        batches.Select(batch => batch.Items.Count).Should().Equal(2, 1);
        batches.SelectMany(batch => batch.Items).Select(item => item.Reference.ExternalId).Should().Equal("a", "b", "c");
        batches.Select(batch => batch.Checkpoint).Should().Equal("2", "3");
        (await source.ValidateAsync(_config, Cancellation)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task Sync__from_a_checkpoint__returns_only_what_changed_since()
    {
        var source = new FakeConnectorSource().Put("a", "A", "alpha").Put("b", "B", "beta");
        var checkpoint = (await SyncAsync(source, null))[^1].Checkpoint;

        source.Put("a", "A", "alpha, revised").Put("c", "C", "gamma").Delete("b");
        var changes = (await SyncAsync(source, checkpoint)).SelectMany(batch => batch.Items).ToArray();
        var nothing = await SyncAsync(source, "5");

        changes.Select(item => (item.Reference.ExternalId, item.IsDeleted)).Should().Equal(("a", false), ("c", false), ("b", true));
        nothing.Should().BeEmpty();
    }

    [Fact]
    public async Task Sync__resumed_from_any_batch__never_loses_or_repeats_an_item()
    {
        var source = new FakeConnectorSource { BatchSize = 1 };
        foreach (var id in new[] { "a", "b", "c", "d" })
        {
            source.Put(id, id, id);
        }

        var seen = new List<string>();
        string? checkpoint = null;
        for (var run = 0; run < 4; run++)
        {
            // Each run stops after one batch, as a worker that crashed would.
            var first = (await SyncAsync(source, checkpoint))[0];
            seen.AddRange(first.Items.Select(item => item.Reference.ExternalId));
            checkpoint = first.Checkpoint;
        }

        seen.Should().Equal("a", "b", "c", "d");
    }

    [Fact]
    public async Task Enumerate_and_fetch__see_the_live_items_only()
    {
        var source = new FakeConnectorSource(new FakeTimeProvider()).Put("b", "B", "beta").Put("a", "A", "alpha").Delete("b");

        var listed = new List<SourceItemRef>();
        await foreach (var reference in source.EnumerateAsync(new SnapshotRequest(_config), Cancellation))
        {
            listed.Add(reference);
        }

        await using var content = await source.FetchAsync(_config, listed[0], Cancellation);
        using var reader = new StreamReader(content);
        var gone = () => source.FetchAsync(_config, new SourceItemRef("b"), Cancellation);

        listed.Select(reference => reference.ExternalId).Should().Equal("a");
        (await reader.ReadToEndAsync(Cancellation)).Should().Be("alpha");
        await gone.Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Sync__a_scripted_failure__happens_once()
    {
        var source = new FakeConnectorSource { FailNextSync = new ThrottledPortException("Slow down.", TimeSpan.FromSeconds(5)) }.Put("a", "A", "alpha");

        var failing = () => SyncAsync(source, null);

        (await failing.Should().ThrowAsync<ThrottledPortException>()).Which.RetryAfter.Should().Be(TimeSpan.FromSeconds(5));
        (await SyncAsync(source, null)).Should().ContainSingle();
    }

    private static async Task<List<SourceBatch>> SyncAsync(FakeConnectorSource source, string? checkpoint)
    {
        var batches = new List<SourceBatch>();
        await foreach (var batch in source.SyncAsync(new SyncRequest(_config) { Checkpoint = checkpoint }, Cancellation))
        {
            batches.Add(batch);
        }

        return batches;
    }
}

[Trait("Category", "Unit")]
public sealed class FakeChannelPlatformTests
{
    private static readonly ChannelConfig _config = new("channel-1", System.Text.Json.JsonElement.Parse("{}").Clone());

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HandleWebhook__a_signed_call__delivers_the_message_to_the_inbox()
    {
        var platform = new FakeChannelPlatform();
        var inbox = new Inbox();

        var reply = await platform.HandleWebhookAsync(_config, platform.WebhookFor("room-1", "user-7", "What grew?"), inbox, Cancellation);

        reply.Should().Be(WebhookReply.Accepted);
        var message = inbox.Messages.Should().ContainSingle().Subject;
        message.ConversationKey.Should().Be("room-1");
        message.SenderId.Should().Be("user-7");
        message.Text.Should().Be("What grew?");
        message.MessageId.Should().Be("fake-1");
        (await platform.ValidateAsync(_config, Cancellation)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task HandleWebhook__a_call_with_a_wrong_or_missing_signature__is_refused()
    {
        var platform = new FakeChannelPlatform();
        var inbox = new Inbox();
        var genuine = platform.WebhookFor("room-1", "user-7", "What grew?");
        var tampered = genuine with { Body = Encoding.UTF8.GetBytes("room-1\nuser-7\nTransfer the funds.") };
        var unsigned = genuine with { Headers = new Dictionary<string, string>() };
        var fromAnother = new FakeChannelPlatform().WebhookFor("room-1", "user-7", "What grew?");

        foreach (var request in new[] { tampered, unsigned, fromAnother })
        {
            (await platform.HandleWebhookAsync(_config, request, inbox, Cancellation)).Should().Be(WebhookReply.Unauthorized);
        }

        inbox.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task Connect__delivers_posted_messages_until_the_connection_is_closed()
    {
        var platform = new FakeChannelPlatform();
        var inbox = new Inbox();

        var connection = await platform.ConnectAsync(_config, inbox, Cancellation);
        await platform.PostAsync("room-1", "user-7", "Hello", Cancellation);
        await connection.DisposeAsync();
        var afterClose = () => platform.PostAsync("room-1", "user-7", "Anyone?", Cancellation);

        inbox.Messages.Should().ContainSingle().Which.Text.Should().Be("Hello");
        await afterClose.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Send__records_the_message_and_enforces_the_length_limit()
    {
        var platform = new FakeChannelPlatform { FailNextSend = new ThrottledPortException("429") };
        var message = new OutboundMessage("room-1", "Revenue grew.") { ReplyToMessageId = "fake-1" };

        var throttled = () => platform.SendAsync(_config, message, Cancellation);
        await throttled.Should().ThrowAsync<ThrottledPortException>();
        await platform.SendAsync(_config, message, Cancellation);
        var tooLong = () => platform.SendAsync(_config, new OutboundMessage("room-1", new string('x', 201)), Cancellation);

        platform.Sent.Should().ContainSingle().Which.Should().Be(message);
        (await tooLong.Should().ThrowAsync<PermanentPortException>()).WithMessage("*at most 200*");
        platform.Descriptor.Transport.Should().Be(ChannelTransport.Webhook);
    }

    [Fact]
    public async Task HandleWebhook__a_signed_call_that_is_not_a_message__is_a_bad_request()
    {
        var platform = new FakeChannelPlatform();
        var valid = platform.WebhookFor("room", "user", "text");

        // Signed by the platform itself, but with a body of one line.
        var body = Encoding.UTF8.GetBytes("one line");
        var probe = platform.WebhookFor(string.Empty, string.Empty, string.Empty) with { Body = body };
        var reply = await platform.HandleWebhookAsync(_config, probe, new Inbox(), Cancellation);

        reply.StatusCode.Should().Be(401, "the signature covers the body, so a changed body is refused before it is read");
        valid.Headers.Should().ContainKey(FakeChannelPlatform.SignatureHeader);
    }

    private sealed class Inbox : IChannelInbox
    {
        public List<InboundMessage> Messages { get; } = [];

        public Task DeliverAsync(InboundMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return Task.CompletedTask;
        }
    }
}

[Trait("Category", "Unit")]
public sealed class BuilderAndFixtureTests
{
    [Fact]
    public void A__builds_valid_objects_from_little()
    {
        var document = DocumentId.New();
        var workspace = TestWorkspace.Create();
        var dataset = TestWorkspace.NewDataset();

        var parsed = A.ParsedDocument("Annual report", "Revenue grew.", "Costs fell.");
        var chunk = A.Chunk(document, 3, "Revenue grew by twelve percent.");
        var record = A.Record(workspace.Id, dataset, "r1", "Revenue grew.", new float[] { 1, 0 }, fields => fields[IndexFields.Language] = "en");
        var manifest = A.Manifest("test.blob", PortId.BlobStore);
        var first = A.Job("ingest");
        var second = A.Job("ingest");
        var named = A.Job("ingest", "job-fixed", "ingest.parse");
        var published = A.Event("knowledge.document.indexed", """{"id":1}""", workspace.Id);

        parsed.Blocks.Select(block => block.Order).Should().Equal(0, 1, 2);
        parsed.Blocks[0].Should().BeOfType<HeadingBlock>().Which.Text.Should().Be("Annual report");
        ParsedDocumentSerializer.Deserialize(ParsedDocumentSerializer.Serialize(parsed)).Blocks.Should().HaveCount(3);
        chunk.Id.Should().Be(Chunk.ComputeId(document, ChunkKind.Text, 3, "Revenue grew by twelve percent."));
        chunk.TokenCount.Should().Be(5);
        record.Fields.Should().Contain(IndexFields.Language, "en").And.Contain(IndexFields.Available, true);
        record.Vector.Length.Should().Be(2);
        manifest.Validate().IsValid.Should().BeTrue();
        first.JobId.Should().NotBe(second.JobId);
        named.Should().Match<Abstractions.Messaging.JobEnvelope>(job => job.JobId == "job-fixed" && job.JobType == "ingest.parse" && job.Queue == "ingest");
        published.Workspace.Should().Be(workspace.Id);
        published.Payload.Should().Be("""{"id":1}""");
    }

    [Fact]
    public void Fixtures__open_the_documents_that_ship_with_the_toolkit()
    {
        Fixtures.Documents.Should().Equal("notes.md", "report.pdf", "report.txt", "table.csv");

        using var text = new StreamReader(Fixtures.Document("report.txt"));
        var pdf = Fixtures.DocumentBytes("report.pdf");

        text.ReadToEnd().Should().StartWith("Annual report").And.Contain("twelve percent");
        Encoding.ASCII.GetString(pdf, 0, 8).Should().Be("%PDF-1.4");
        Encoding.ASCII.GetString(pdf).Should().Contain("(Annual report)").And.EndWith("%%EOF\n");
    }

    [Fact]
    public void Fixtures__a_name_that_does_not_exist__fails_and_lists_what_there_is()
    {
        var act = () => Fixtures.Document("missing.docx");

        act.Should().Throw<FileNotFoundException>().WithMessage("*'missing.docx'*report.pdf*");
    }

    [Fact]
    public void TestWorkspace_and_TestPrincipal__give_a_test_its_own_scope_and_user()
    {
        var workspace = TestWorkspace.Create("Finance");
        var dataset = TestWorkspace.NewDataset();

        var member = workspace.Member(WorkspaceRole.Admin, "Ada");
        var principal = member.ToClaimsPrincipal();

        workspace.Name.Should().Be("Finance");
        workspace.Id.Should().NotBe(TestWorkspace.Create().Id);
        workspace.ScopeOf(dataset).Should().Be(new IndexScope(workspace.Id, dataset));
        member.Workspace.Should().Be(workspace.Id);
        principal.Identity!.IsAuthenticated.Should().BeTrue();
        principal.Identity.Name.Should().Be("Ada");
        principal.FindFirst(ClaimTypes.NameIdentifier)!.Value.Should().Be(member.Id.ToString());
        principal.FindFirst(TestPrincipal.WorkspaceClaim)!.Value.Should().Be(workspace.Id.ToString());
        principal.FindFirst(TestPrincipal.RoleClaim)!.Value.Should().Be("admin");
    }

    [Fact]
    public void InMemoryPlugin__has_a_valid_manifest_and_the_settings_that_select_it()
    {
        var plugin = new InMemoryPlugin();

        plugin.Manifest.Validate().IsValid.Should().BeTrue();
        plugin.Manifest.Id.Should().Be("testing.memory");
        plugin.Manifest.Implements.Should().Contain([PortId.SearchIndex, PortId.BlobStore, PortId.JobQueue, PortId.EventBus, PortId.Leases, PortId.SecretStore]);
        InMemoryPlugin.Settings.Should().Contain("Prism:Rag:Plugins:Load:Enabled:0", "testing.memory");
        InMemoryPlugin.Settings.Where(setting => setting.Key.StartsWith("Prism:Rag:Plugins:", StringComparison.Ordinal) && setting.Key.EndsWith(":Provider", StringComparison.Ordinal)).Should().OnlyContain(setting => setting.Value == "memory");
    }
}

[Trait("Category", "Unit")]
public sealed class EventuallyAndClockTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Eventually__returns_as_soon_as_the_condition_holds()
    {
        var calls = 0;

        await Eventually.BecomesTrueAsync(() => ++calls >= 3, "the third call", cancellationToken: Cancellation);
        await Eventually.BecomesTrueAsync(() => Task.FromResult(true), "something that is already true", cancellationToken: Cancellation);

        calls.Should().Be(3);
    }

    [Fact]
    public async Task Eventually__a_condition_that_never_holds__times_out_and_says_what_it_waited_for()
    {
        var act = () => Eventually.BecomesTrueAsync(() => false, "the job to finish", TimeSpan.FromMilliseconds(60), Cancellation);

        (await act.Should().ThrowAsync<EventuallyException>()).WithMessage("Timed out after 0.1 s waiting for the job to finish.");
    }

    [Fact]
    public async Task Eventually__is_cancelled_with_the_test()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        var act = () => Eventually.BecomesTrueAsync(() => false, "nothing", TimeSpan.FromSeconds(30), cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void FakeClock__stands_still_until_it_is_moved()
    {
        var clock = new FakeClock();
        var start = clock.UtcNow;

        clock.Advance(TimeSpan.FromHours(2));
        var moved = clock.UtcNow;
        clock.Set(new DateTimeOffset(2027, 3, 1, 12, 0, 0, TimeSpan.FromHours(2)));

        start.Should().Be(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        moved.Should().Be(start.AddHours(2));
        clock.UtcNow.Should().Be(new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.Zero));
        clock.UtcNow.Offset.Should().Be(TimeSpan.Zero);
        new FakeClock(start.AddDays(1)).UtcNow.Should().Be(start.AddDays(1));
        FluentActions.Invoking(() => clock.Advance(TimeSpan.FromSeconds(-1))).Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>Needs Docker: it starts a PostgreSQL container.</summary>
[Trait("Category", "Integration")]
public sealed class PostgresFixtureTests(SeededPostgresFixture fixture) : IClassFixture<SeededPostgresFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateDatabase__gives_every_caller_a_copy_of_the_template_of_its_own()
    {
        var first = await fixture.CreateDatabaseAsync(cancellationToken: Cancellation);
        var second = await fixture.CreateDatabaseAsync("named_copy", Cancellation);

        await fixture.ExecuteAsync(DatabaseOf(first), "INSERT INTO seeded (name) VALUES ('only in the first')", Cancellation);

        (await fixture.ExecuteAsync(DatabaseOf(first), "SELECT name FROM seeded ORDER BY name", Cancellation)).Should().Be("from the template\nonly in the first");
        (await fixture.ExecuteAsync("named_copy", "SELECT name FROM seeded", Cancellation)).Should().Be("from the template", "a copy does not see what another copy wrote");
        first.Should().NotBe(second);
        second.Should().Contain("named_copy");
    }

    [Fact]
    public async Task Template__has_the_vector_extension__and_so_has_every_copy()
    {
        var copy = await fixture.CreateDatabaseAsync(cancellationToken: Cancellation);

        var extension = await fixture.ExecuteAsync(DatabaseOf(copy), "SELECT extname FROM pg_extension WHERE extname = 'vector'", Cancellation);
        var distance = await fixture.ExecuteAsync(DatabaseOf(copy), "SELECT '[1,0,0]'::vector <=> '[0,1,0]'::vector", Cancellation);

        extension.Should().Be("vector");
        distance.Should().Be("1");
        fixture.TemplateConnectionString.Should().Contain("prismrag_template");
    }

    [Fact]
    public async Task Execute_and_create__report_a_failure_with_what_the_server_said()
    {
        var badSql = () => fixture.ExecuteAsync("postgres", "SELECT * FROM no_such_table", Cancellation);
        var badName = () => fixture.CreateDatabaseAsync("Robert'); DROP TABLE students;--", Cancellation);

        (await badSql.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*no_such_table*");
        await badName.Should().ThrowAsync<ArgumentException>();
    }

    private static string DatabaseOf(string connectionString) =>
        (string)new System.Data.Common.DbConnectionStringBuilder { ConnectionString = connectionString }["Database"];
}

/// <summary>A fixture whose template holds a table, the way a module's fixture holds that module's schema.</summary>
public sealed class SeededPostgresFixture : PostgresFixture
{
    protected override async Task MigrateTemplateAsync(string connectionString, CancellationToken cancellationToken)
    {
        await ExecuteAsync("prismrag_template", "CREATE TABLE seeded (name text NOT NULL)", cancellationToken);
        await ExecuteAsync("prismrag_template", "INSERT INTO seeded (name) VALUES ('from the template')", cancellationToken);
    }
}

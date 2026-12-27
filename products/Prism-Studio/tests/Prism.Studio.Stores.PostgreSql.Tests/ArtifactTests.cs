using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Prism.Studio.Artefacts;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Stores.PostgreSql.Tests;

/// <summary>T1.3: the artefact store writes once, refuses a different content under a key, and is read by its own workspace only.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ArtifactWriterTests(PostgreSqlFixture postgres)
{
    internal static PublishedArtefact Artefact(string workspace, string name, string version, string json, DateTimeOffset? expires = null)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        return new PublishedArtefact(new WorkspaceId(workspace), new ArtefactRef(ArtefactKind.Agent, name, version))
        {
            Schema = "prism.studio/agent/1",
            Content = bytes,
            ContentHash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ExpiresAt = expires,
        };
    }

    [Fact]
    public async Task A_second_write_of_the_same_content_adds_nothing()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlArtifactWriter(db.Source, TimeProvider.System);
        var artefact = Artefact("acme", "support--triage", "v1", """{"name":"support--triage"}""");
        (await writer.AddAsync(artefact, TestContext.Current.CancellationToken)).Should().BeTrue();
        (await writer.AddAsync(artefact, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    [Fact]
    public async Task The_same_key_with_other_content_is_refused()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlArtifactWriter(db.Source, TimeProvider.System);
        await writer.AddAsync(Artefact("acme", "support--triage", "v1", """{"a":1}"""), TestContext.Current.CancellationToken);
        await FluentActions.Awaiting(() => writer.AddAsync(Artefact("acme", "support--triage", "v1", """{"a":2}"""), TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<ArtefactCollisionException>();
    }

    [Fact]
    public async Task An_update_of_an_artefact_is_refused_by_the_database()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        await new PostgreSqlArtifactWriter(db.Source, TimeProvider.System).AddAsync(Artefact("acme", "support--triage", "v1", "{}"), TestContext.Current.CancellationToken);
        await using var tx = await db.Source.BeginForAsync(new WorkspaceId("acme"), TestContext.Current.CancellationToken);
        await using var update = tx.Command("UPDATE prism_studio.published_artefacts SET content = '\\x7b7d7d'::bytea");
        await FluentActions.Awaiting(() => update.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).Should().ThrowAsync<PostgresException>().WithMessage("*never changes*");
    }

    [Fact]
    public async Task A_test_artefacts_expiry_may_be_cleared_and_nothing_else()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        await new PostgreSqlArtifactWriter(db.Source, TimeProvider.System)
            .AddAsync(Artefact("acme", "support--triage", "v1", "{}", DateTimeOffset.UtcNow.AddHours(1)), TestContext.Current.CancellationToken);
        await using var tx = await db.Source.BeginForAsync(new WorkspaceId("acme"), TestContext.Current.CancellationToken);
        await using var clear = tx.Command("UPDATE prism_studio.published_artefacts SET test_expires_at = NULL");
        (await clear.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).Should().Be(1);
    }
}

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ArtifactReaderTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_workspace_reads_only_its_own()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var artefact = ArtifactWriterTests.Artefact("acme", "support--triage", "v1", """{"name":"support--triage"}""");
        await new PostgreSqlArtifactWriter(db.Source, TimeProvider.System).AddAsync(artefact, TestContext.Current.CancellationToken);
        var reader = new PostgreSqlArtifactReader(db.Source);

        var read = await reader.FindAsync(new WorkspaceId("acme"), artefact.Ref, TestContext.Current.CancellationToken);
        read!.Content.ToArray().Should().Equal(artefact.Content.ToArray());
        read.ContentHash.Should().Be(artefact.ContentHash);
        read.Schema.Should().Be("prism.studio/agent/1");
        (await reader.FindAsync(new WorkspaceId("globex"), artefact.Ref, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task An_unknown_version_is_null()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        (await new PostgreSqlArtifactReader(db.Source).FindAsync(new WorkspaceId("acme"), new ArtefactRef(ArtefactKind.Workflow, "x--y", "1.0.0"), TestContext.Current.CancellationToken))
            .Should().BeNull();
    }

    [Fact]
    public async Task A_pinned_name_resolves_to_its_one_artefact_and_two_resolve_to_none()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var writer = new PostgreSqlArtifactWriter(db.Source, TimeProvider.System);
        var reader = new PostgreSqlArtifactReader(db.Source);
        var pinned = ArtefactNames.Pinned("support--billing", "0123456789abcdef");
        await writer.AddAsync(ArtifactWriterTests.Artefact("acme", pinned, "0123456789abcdef", "{}"), TestContext.Current.CancellationToken);
        (await reader.FindOnlyVersionAsync(new WorkspaceId("acme"), pinned, TestContext.Current.CancellationToken))!.Ref.Version.Should().Be("0123456789abcdef");

        await writer.AddAsync(ArtifactWriterTests.Artefact("acme", pinned, "fedcba9876543210", "{\"b\":1}"), TestContext.Current.CancellationToken);
        (await reader.FindOnlyVersionAsync(new WorkspaceId("acme"), pinned, TestContext.Current.CancellationToken)).Should().BeNull("two artefacts under one pinned name is a defect");

        await writer.AddAsync(ArtifactWriterTests.Artefact("acme", "support--other", "v", "{}"), TestContext.Current.CancellationToken);
        (await reader.FindOnlyVersionAsync(new WorkspaceId("acme"), "support--other", TestContext.Current.CancellationToken)).Should().BeNull("an ordinary name is never looked up without a version");
    }

    [Fact]
    public async Task A_blob_is_read_by_its_workspace()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var hash = new string('b', 64);
        using (Prism.Studio.Infrastructure.Tenancy.WorkspaceScope.Begin(new WorkspaceId("acme")))
        {
            await using var tx = await db.Source.BeginAsync(TestContext.Current.CancellationToken);
            await using var insert = tx.Command("INSERT INTO prism_studio.blobs (workspace_id, hash, size_bytes, media_type, content, created_at) VALUES ('acme', @h, 3, 'text/plain', '\\x616263'::bytea, now())");
            insert.Parameters.AddWithValue("h", hash);
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }

        var reader = new PostgreSqlArtifactReader(db.Source);
        await using (var stream = await reader.OpenBlobAsync(new WorkspaceId("acme"), hash, TestContext.Current.CancellationToken))
        {
            new StreamReader(stream!).ReadToEnd().Should().Be("abc");
        }

        (await reader.OpenBlobAsync(new WorkspaceId("globex"), hash, TestContext.Current.CancellationToken)).Should().BeNull();
    }

    [Fact]
    public async Task A_database_that_is_down_is_an_exception_not_a_null()
    {
        await using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=x;Password=y;Timeout=2");
        var reader = new PostgreSqlArtifactReader(new StudioDataSource(source));
        await FluentActions.Awaiting(() => reader.FindAsync(new WorkspaceId("acme"), new ArtefactRef(ArtefactKind.Agent, "a--b", "v"), TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<ArtefactStoreUnavailableException>();
        await FluentActions.Awaiting(() => reader.OpenBlobAsync(new WorkspaceId("acme"), "h", TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<ArtefactStoreUnavailableException>();
        await FluentActions.Awaiting(() => reader.FindOnlyVersionAsync(new WorkspaceId("acme"), ArtefactNames.Pinned("support--triage", "0123456789abcdef"), TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<ArtefactStoreUnavailableException>();
    }

    [Fact]
    public async Task A_database_that_answers_with_an_error_is_that_error_not_unavailability()
    {
        // A database without the schema answers: the failure is the query's, and is not mistaken for a store that cannot be reached.
        var owner = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(owner);
        var reader = new PostgreSqlArtifactReader(new StudioDataSource(source));
        await FluentActions.Awaiting(() => reader.FindAsync(new WorkspaceId("acme"), new ArtefactRef(ArtefactKind.Agent, "a--b", "v"), TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<PostgresException>();
        await FluentActions.Awaiting(() => reader.OpenBlobAsync(new WorkspaceId("acme"), "h", TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public void Only_the_kinds_of_artefact_have_a_stored_name()
    {
        PostgreSqlArtifactReader.KindName(ArtefactKind.Agent).Should().Be("agent");
        PostgreSqlArtifactReader.KindName(ArtefactKind.Workflow).Should().Be("workflow");
        FluentActions.Invoking(() => PostgreSqlArtifactReader.KindName((ArtefactKind)99)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task A_plan_written_by_one_instance_is_read_by_another_after_a_restart()
    {
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var artefact = ArtifactWriterTests.Artefact("acme", "support--triage", "v1", "{}");
        await new PostgreSqlArtifactWriter(db.Source, TimeProvider.System).AddAsync(artefact, TestContext.Current.CancellationToken);
        await using var otherInstance = NpgsqlDataSource.Create(db.AppConnectionString);
        (await new PostgreSqlArtifactReader(new StudioDataSource(otherInstance)).FindAsync(new WorkspaceId("acme"), artefact.Ref, TestContext.Current.CancellationToken))
            .Should().NotBeNull();
    }
}

/// <summary>T2.3: the names of a workspace's secrets, never their values, under its row-level security.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SecretNamesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_name_is_recorded_once_and_seen_by_its_workspace_alone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var names = new PostgreSqlSecretNames(db.Source, TimeProvider.System);
        (await names.AddAsync(new WorkspaceId("acme"), "orders-api", "user:ana", "The orders service.", ct)).Should().BeTrue();
        (await names.AddAsync(new WorkspaceId("acme"), "orders-api", "user:ana", null, ct)).Should().BeFalse();
        (await names.AddAsync(new WorkspaceId("acme"), "billing", "user:ana", null, ct)).Should().BeTrue();
        var listed = await names.ListAsync(new WorkspaceId("acme"), ct);
        listed.Select(n => n.Name).Should().Equal("billing", "orders-api");
        listed[1].Description.Should().Be("The orders service.");
        listed[0].Description.Should().BeNull();
        (await names.ListAsync(new WorkspaceId("globex"), ct)).Should().BeEmpty();
        await FluentActions.Awaiting(async () => await names.AddAsync(new WorkspaceId("acme"), "Bad Name", "user:ana", null, ct)).Should().ThrowAsync<Npgsql.PostgresException>();
    }
}

/// <summary>T2.7: the effect ledger.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RunEffectLedgerTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_key_is_begun_once_found_after_a_restart_and_kept_to_its_workspace()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var ledger = new PostgreSqlRunEffectLedger(db.Source, TimeProvider.System);
        var run = new RunId("run_1");
        var key = Prism.Studio.Effects.IdempotencyKeys.For(run, "send", 3, 0);
        key.Should().Be("run_1/send/3/0");
        (await ledger.BeginAsync(new WorkspaceId("acme"), run, key, ct)).Should().BeTrue();
        (await ledger.BeginAsync(new WorkspaceId("acme"), run, key, ct)).Should().BeFalse();
        (await ledger.FindAsync(new WorkspaceId("acme"), run, key, ct)).Should().Be(Prism.Studio.Effects.EffectState.Begun);
        await ledger.CompleteAsync(new WorkspaceId("acme"), run, key, ct);

        await using var restarted = Npgsql.NpgsqlDataSource.Create(db.AppConnectionString);
        var again = new PostgreSqlRunEffectLedger(new StudioDataSource(restarted), TimeProvider.System);
        (await again.FindAsync(new WorkspaceId("acme"), run, key, ct)).Should().Be(Prism.Studio.Effects.EffectState.Completed);
        (await again.FindAsync(new WorkspaceId("globex"), run, key, ct)).Should().BeNull();
        (await again.BeginAsync(new WorkspaceId("globex"), run, key, ct)).Should().BeTrue();
        (await again.FindAsync(new WorkspaceId("acme"), run, "other", ct)).Should().BeNull();
        FluentActions.Invoking(() => Prism.Studio.Effects.IdempotencyKeys.For(run, "", 0, 0)).Should().Throw<ArgumentException>();
    }
}

/// <summary>T7.3: the runtime pack's timers in <c>runtime_timers</c>: a node's step has one timer; a due timer is claimed once across workspaces, also
/// by two claims at the same time; a later one waits.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class RuntimeTimerStoreTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_due_timer_is_claimed_once_across_workspaces_and_a_later_one_waits()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = await StoreDatabase.CreateAsync(postgres);
        var store = new PostgreSqlRuntimeTimerStore(db.Source);
        var now = DateTimeOffset.UtcNow;
        await store.ScheduleAsync(new Prism.Studio.Effects.RuntimeTimer(new WorkspaceId("acme"), "i1", "pause", 2, now.AddSeconds(-2)), ct);
        await store.ScheduleAsync(new Prism.Studio.Effects.RuntimeTimer(new WorkspaceId("acme"), "i1", "pause", 2, now.AddSeconds(-9)), ct);
        await store.ScheduleAsync(new Prism.Studio.Effects.RuntimeTimer(new WorkspaceId("globex"), "i2", "wait", 4, now.AddSeconds(-1)), ct);
        await store.ScheduleAsync(new Prism.Studio.Effects.RuntimeTimer(new WorkspaceId("acme"), "i3", "pause", 2, now.AddMinutes(5)), ct);

        var claims = await Task.WhenAll(store.ClaimDueAsync(now, 10, ct).AsTask(), store.ClaimDueAsync(now, 10, ct).AsTask());

        var claimed = claims.SelectMany(c => c).ToList();
        claimed.Select(t => (t.Workspace.Value, t.Instance, t.Node, t.Step)).Should().BeEquivalentTo([("acme", "i1", "pause", 2), ("globex", "i2", "wait", 4)],
            "each due timer is claimed once, whoever claims");
        claimed.Single(t => t.Instance == "i1").Due.Should().BeCloseTo(now.AddSeconds(-2), TimeSpan.FromMilliseconds(1), "the step's second schedule changed nothing");
        (await store.ClaimDueAsync(now, 10, ct)).Should().BeEmpty();
        (await store.ClaimDueAsync(now.AddMinutes(10), 10, ct)).Should().ContainSingle().Which.Instance.Should().Be("i3");
    }
}

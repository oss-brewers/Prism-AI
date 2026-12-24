using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>What the content tests share: PostgreSQL stores with a key provider and a redactor, a run that writes every kind of content with a
/// marker, and a scan of every column of the schema for the marker, which is what a dump of the database would show.</summary>
internal static class Protected
{
    public const string Marker = "PLAINTEXT-MARKER-7f3a";

    public static PostgreSqlStores Stores(string app, IKeyProvider? keys, IRedactor? redactor = null, bool lossy = false, Files.FileLimits? files = null) =>
        PostgreSqlStores.Create(app, new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)), o => o.AllowInsecureTransport = true,
            new ContentProtector(redactor, keys, lossy), files);

    public static JsonElement Json(string text) => JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = text });

    /// <summary>Writes a run with every content column: its input, a response with a call, a decision with edited arguments, a result, a commit
    /// with a message, the session's state and the output, and a file of two chunks.</summary>
    public static async Task<(RunRecord Run, FileRecord File)> WriteEverythingAsync(PostgreSqlStores stores, TenantId tenant)
    {
        var newRun = Make.Run() with { Input = [Make.Message("user", $"input {Marker}", Make.Next()) with { Run = null }] };
        newRun = newRun with { Input = [newRun.Input[0] with { Run = newRun.Id }] };
        var run = (await stores.Runs.CreateAsync(tenant, newRun, default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Json($"response {Marker}") },
            [Make.Call("c1") with { Arguments = Json($"arguments {Marker}"), Verdict = ToolVerdict.Approval, EffectiveArguments = Json($"screened {Marker}") }], default);
        await stores.Journal.RecordDecisionsAsync(tenant, run.Id, 0,
            [new ToolCallDecision { CallId = "c1", Decision = ToolDecisionKind.Approved, DecidedBy = "lead", EffectiveArguments = Json($"edited {Marker}"), At = Make.Next() }], default);
        await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default);
        await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result() with { Result = Json($"result {Marker}") }, Make.Audit("c1"), default);
        var end = new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = $"output {Marker}" };
        var commit = Make.Commit("host-1", run.Id, 0, end) with { Messages = [Make.Message("assistant", $"message {Marker}", Make.Next(), run.Id, 0)], SessionState = Json($"state {Marker}") };
        await stores.Journal.CommitStepAsync(tenant, run.Id, 0, commit, default);
        await stores.Sessions.AppendAsync(tenant, run.Session, (await stores.Sessions.GetAsync(tenant, run.Session, default))!.NextSeq,
            [Make.Message("user", $"later {Marker}", Make.Next())], default);
        var content = Enumerable.Range(0, 300_000).SelectMany(_ => Encoding.ASCII.GetBytes(Marker)).Take(300_000).ToArray();
        var file = await stores.Files.WriteAsync(tenant, new NewFile { Name = "notes.txt", MediaType = "text/plain", Run = run.Id, CreatedAt = Make.Next() }, new MemoryStream(content), default);
        return (run, file);
    }

    /// <summary>Every column of every table of <c>prism_agents</c> where the marker appears in clear, read as the owner, past row-level security:
    /// what a dump of the database would show.</summary>
    public static async Task<List<string>> ScanAsync(string owner, string marker = Marker)
    {
        var found = new List<string>();
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        var columns = new List<(string Table, string Column, string Type)>();
        await using (var list = new NpgsqlCommand("""
            SELECT c.table_name, c.column_name, c.data_type FROM information_schema.columns c
            JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
            WHERE c.table_schema = 'prism_agents' AND c.data_type IN ('bytea', 'text', 'json', 'jsonb', 'character varying')
            """, connection))
        await using (var reader = await list.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                columns.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        foreach (var (table, column, type) in columns)
        {
            var condition = type == "bytea" ? $"position(convert_to($1, 'UTF8') in \"{column}\") > 0" : $"\"{column}\"::text LIKE '%' || $1 || '%'";
            await using var command = new NpgsqlCommand($"SELECT count(*) FROM prism_agents.\"{table}\" WHERE {condition}", connection);
            command.Parameters.Add(new NpgsqlParameter { Value = marker });
            if ((long)(await command.ExecuteScalarAsync())! > 0)
            {
                found.Add($"{table}.{column}");
            }
        }

        return found;
    }

    /// <summary>The key ids of every encrypted value of a tenant's content, and the number of values in clear.</summary>
    public static async Task<(HashSet<string> KeyIds, int Clear)> KeysOfAsync(string owner, TenantId tenant)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var clear = 0;
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync();
        foreach (var (table, column) in new[] { ("sessions", "state"), ("session_messages", "content"), ("runs", "output"), ("run_steps", "response"),
                     ("run_tool_calls", "arguments"), ("run_tool_calls", "effective_arguments"), ("run_tool_calls", "result"), ("file_chunks", "data") })
        {
            await using var command = new NpgsqlCommand($"SELECT {column} FROM prism_agents.{table} WHERE tenant_id = $1 AND {column} IS NOT NULL", connection);
            command.Parameters.Add(new NpgsqlParameter { Value = tenant.Value });
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (ContentEnvelope.KeyId(reader.GetFieldValue<byte[]>(0)) is { } id)
                {
                    ids.Add(id);
                }
                else
                {
                    clear++;
                }
            }
        }

        return (ids, clear);
    }
}

/// <summary>WP-3.9: content columns hold ciphertext when a key provider is registered (design 02, section 9; NFR-SEC-4), bound to their tenant and
/// row, with tampering detected, while the columns that describe the content stay queryable.</summary>
[Trait("Category", "Integration")]
public sealed class ContentEncryptionTests(PostgresFixture db)
{
    [Fact]
    public async Task A_scan_of_every_column_like_a_dump_finds_no_content_in_clear_and_the_stores_read_it_back()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]));
        var tenant = Make.Tenant("encrypt");
        var (run, file) = await Protected.WriteEverythingAsync(stores, tenant);

        (await Protected.ScanAsync(owner)).Should().BeEmpty("every content column is encrypted");
        var (ids, clear) = await Protected.KeysOfAsync(owner, tenant);
        (ids.SetEquals(["dev-1"]), clear).Should().Be((true, 0));

        var read = await stores.Runs.GetAsync(tenant, run.Id, default);
        read!.Output.Should().Be($"output {Protected.Marker}");
        var step = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        step.Response.Response.GetProperty("text").GetString().Should().Be($"response {Protected.Marker}");
        var call = step.Calls.Single();
        (call.Arguments.GetProperty("text").GetString(), call.EffectiveArguments!.Value.GetProperty("text").GetString(), call.Result!.Value.GetProperty("text").GetString())
            .Should().Be(($"arguments {Protected.Marker}", $"edited {Protected.Marker}", $"result {Protected.Marker}"));
        var messages = await stores.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync();
        messages.Select(m => m.Content.GetProperty("text").GetString()).Should().Equal($"input {Protected.Marker}", $"message {Protected.Marker}", $"later {Protected.Marker}");
        (await stores.Sessions.GetAsync(tenant, run.Session, default))!.State!.Value.GetProperty("text").GetString().Should().Be($"state {Protected.Marker}");
        await using var stream = await stores.Files.OpenReadAsync(tenant, file.Id, default);
        var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        copy.Length.Should().Be(300_000);
    }

    [Fact]
    public async Task A_value_decrypts_only_with_its_tenants_key_and_in_its_own_row()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]));
        var (acme, globex) = (Make.Tenant("acme"), Make.Tenant("globex"));
        var mine = (await stores.Runs.CreateAsync(acme, Make.Run(), default)).Run!;
        var theirs = (await stores.Runs.CreateAsync(globex, Make.Run(), default)).Run!;
        var other = (await stores.Runs.CreateAsync(acme, Make.Run(), default)).Run!;
        foreach (var run in new[] { (acme, mine), (globex, theirs), (acme, other) })
        {
            await stores.Journal.RecordResponseAsync(run.Item1, run.Item2.Id, 0, Make.Response(), [], default);
            await stores.Journal.CommitStepAsync(run.Item1, run.Item2.Id, 0, Make.Commit("h", run.Item2.Id, 0, new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = "secret" }), default);
        }

        // A ciphertext copied into another tenant's run, or another run of the same tenant, does not decrypt there.
        await PostgresFixture.ExecuteAsync(owner, "UPDATE prism_agents.runs SET output = (SELECT output FROM prism_agents.runs WHERE id = $1) WHERE id IN ($2, $3)",
            mine.Id.Value, theirs.Id.Value, other.Id.Value);
        foreach (var (tenant, run) in new[] { (globex, theirs), (acme, other) })
        {
            var read = () => stores.Runs.GetAsync(tenant, run.Id, default).AsTask();
            (await read.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ContentCorrupt);
        }

        (await stores.Runs.GetAsync(acme, mine.Id, default))!.Output.Should().Be("secret");
    }

    [Fact]
    public async Task A_changed_ciphertext_is_detected_on_read()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]));
        var tenant = Make.Tenant("tamper");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await PostgresFixture.ExecuteAsync(owner,
            "UPDATE prism_agents.session_messages SET content = set_byte(content, length(content) - 1, get_byte(content, length(content) - 1) # 1) WHERE tenant_id = $1",
            tenant.Value);

        var read = () => stores.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync().AsTask();
        var error = (await read.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.ContentCorrupt);
        error.Message.Should().Contain("session_messages.content").And.NotContain("Where is my order");
    }

    [Fact]
    public async Task The_columns_that_describe_content_stay_queryable_and_the_hashes_are_of_the_content_before_encryption()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]));
        var tenant = Make.Tenant("meta");
        var (run, _) = await Protected.WriteEverythingAsync(stores, tenant);

        (await stores.Runs.ListAsync(tenant, new RunQuery { Status = RunStatus.Completed, Agent = "support" }, default)).Items.Should().ContainSingle(r => r.Id == run.Id);
        (await PostgresFixture.ScalarAsync(owner, "SELECT tool FROM prism_agents.run_tool_calls WHERE tenant_id = $1 AND state = 'completed'", tenant.Value)).Should().Be("cancel_order");
        var sha = (byte[])(await PostgresFixture.ScalarAsync(owner, "SELECT result_sha256 FROM prism_agents.run_tool_calls WHERE tenant_id = $1", tenant.Value))!;
        sha.Should().Equal(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Protected.Json($"result {Protected.Marker}").GetRawText())));
    }
}

/// <summary>WP-3.9: keys rotate without downtime, and a rekey retires an old key (design 02, section 9).</summary>
[Trait("Category", "Integration")]
public sealed class KeyRotationTests(PostgresFixture db)
{
    [Fact]
    public async Task Values_written_before_a_rotation_are_still_read_and_new_values_use_the_new_key()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        var keys = new DevelopmentKeyProvider(new byte[32]);
        await using var stores = Protected.Stores(app, keys);
        var tenant = Make.Tenant("rotate");
        var before = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;

        keys.Rotate();
        var after = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;

        (await Protected.KeysOfAsync(owner, tenant)).KeyIds.Should().BeEquivalentTo(["dev-1", "dev-2"]);
        foreach (var run in new[] { before, after })
        {
            (await stores.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync()).Should().ContainSingle();
        }
    }

    [Fact]
    public async Task A_rekey_converts_every_value_and_can_be_interrupted_and_resumed()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        var keys = new DevelopmentKeyProvider(new byte[32]);
        var tenant = Make.Tenant("rekey");
        await using (var plain = Protected.Stores(app, keys: null))
        {
            await plain.Runs.CreateAsync(tenant, Make.Run(), default);
        }

        await using var stores = Protected.Stores(app, keys);
        for (var i = 0; i < 3; i++)
        {
            await Protected.WriteEverythingAsync(stores, tenant);
        }

        keys.Rotate();
        var (_, clear) = await Protected.KeysOfAsync(owner, tenant);
        clear.Should().BePositive("the run written before a key provider was registered is in clear");

        // Interrupted after two batches, resumed from the cursor of the second.
        var first = await stores.Rekey.RekeyBatchAsync(tenant, null, 2, default);
        var second = await stores.Rekey.RekeyBatchAsync(tenant, first.NextCursor, 2, default);
        (first.Examined, second.NextCursor).Should().Be((2, second.NextCursor));
        second.NextCursor.Should().NotBeNull();
        var rest = await stores.Rekey.RekeyAsync(tenant, second.NextCursor, batchSize: 3);

        (first.Rewritten + second.Rewritten + rest).Should().BePositive();
        var (ids, after) = await Protected.KeysOfAsync(owner, tenant);
        (ids.SetEquals(["dev-2"]), after).Should().Be((true, 0));
        (await stores.Rekey.RekeyAsync(tenant)).Should().Be(0, "a second rekey has nothing left to do");
        (await Protected.ScanAsync(owner)).Should().BeEmpty();
        (await stores.Runs.ListAsync(tenant, new RunQuery(), default)).Items.Should().HaveCount(4);
    }

    [Fact]
    public async Task A_missing_key_fails_the_read_with_a_clear_error_and_a_rekey_needs_a_key_provider()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        var tenant = Make.Tenant("missing");
        RunRecord run;
        await using (var writer = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32])))
        {
            run = (await writer.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        }

        await using var reader = Protected.Stores(app, new LostKeys());
        var read = () => reader.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync().AsTask();
        var error = (await read.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Retryable).Should().Be((AgentErrorCodes.ContentKeyUnavailable, false));
        error.Message.Should().Contain("'dev-1'");

        await using var none = Protected.Stores(app, keys: null);
        var rekey = () => none.Rekey.RekeyAsync(tenant).AsTask();
        await rekey.Should().ThrowAsync<InvalidOperationException>().WithMessage("*key provider*");
        var bad = () => reader.Rekey.RekeyBatchAsync(tenant, "not a cursor", 10, default).AsTask();
        await bad.Should().ThrowAsync<ArgumentException>();
    }

    private sealed class LostKeys : IKeyProvider
    {
        private readonly DevelopmentKeyProvider _other = new(Enumerable.Repeat((byte)7, 32).ToArray());

        public ValueTask<DataKey> GetCurrentKeyAsync(TenantId tenant, string purpose, CancellationToken ct) => _other.GetCurrentKeyAsync(tenant, purpose, ct);

        public ValueTask<DataKey?> GetKeyAsync(TenantId tenant, string purpose, string keyId, CancellationToken ct) => ValueTask.FromResult<DataKey?>(null);
    }
}

/// <summary>WP-3.9 on PostgreSQL: what a resumed step needs exactly is kept exact and encrypted until the step's commit puts its redacted form in
/// its place, in the same transaction; with the lossy resume it is redacted at once; a redactor that fails stores nothing (design 02, section 9;
/// ADR-017).</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlRedactionTests(PostgresFixture db)
{
    [Fact]
    public async Task The_response_and_arguments_stay_exact_until_the_commit_and_are_then_redacted_with_nothing_exact_left_behind()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]), new Masking());
        var tenant = Make.Tenant("redact");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Protected.Json("call SECRET") },
            [Make.Call("c1") with { Arguments = Protected.Json("SECRET-1"), Verdict = ToolVerdict.Approval }], default);

        var pending = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        (pending.Response.Response.GetProperty("text").GetString(), pending.Calls[0].Arguments.GetProperty("text").GetString()).Should().Be(("call SECRET", "SECRET-1"));
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.run_tool_calls WHERE tenant_id = $1 AND arguments_redacted IS NOT NULL", tenant.Value)).Should().Be(1L);

        await stores.Journal.RecordDecisionsAsync(tenant, run.Id, 0,
            [new ToolCallDecision { CallId = "c1", Decision = ToolDecisionKind.Approved, DecidedBy = "lead", EffectiveArguments = Protected.Json("SECRET-2"), At = Make.Next() }], default);
        await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default);
        await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result() with { Result = Protected.Json("SECRET done") }, Make.Audit("c1"), default);
        (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!.Calls[0].Result!.Value.GetProperty("text").GetString().Should().Be("[redacted] done",
            "a result is not needed exactly, and is redacted when it is recorded");
        (await stores.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("h", run.Id, 0), default)).Should().Be(StepCommitResult.Committed);

        var committed = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        committed.Response.Response.GetProperty("text").GetString().Should().Be("call [redacted]");
        (committed.Calls[0].Arguments.GetProperty("text").GetString(), committed.Calls[0].EffectiveArguments!.Value.GetProperty("text").GetString())
            .Should().Be(("[redacted]-1", "[redacted]-2"));
        (await PostgresFixture.ScalarAsync(owner, """
            SELECT (SELECT count(*) FROM prism_agents.run_tool_calls WHERE tenant_id = $1 AND (arguments_redacted IS NOT NULL OR effective_arguments_redacted IS NOT NULL))
                 + (SELECT count(*) FROM prism_agents.run_steps WHERE tenant_id = $1 AND response_redacted IS NOT NULL)
            """, tenant.Value)).Should().Be(0L, "the exact forms are gone with the commit");
        (await stores.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("h", run.Id, 0), default)).Should().Be(StepCommitResult.AlreadyCommitted);
    }

    [Fact]
    public async Task A_run_that_ends_while_a_step_waits_for_approval_keeps_nothing_exact_in_the_transaction_that_ends_it()
    {
        // WP-9.4, R-20: an expiry, a cancellation or a limit ends the run with no commit of the waiting step; the projection of the end swaps in the
        // redacted forms, whichever host wrote it.
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]), new Masking());
        var tenant = Make.Tenant("ended");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Protected.Json("call SECRET") },
            [Make.Call("c1") with { Arguments = Protected.Json("SECRET-1"), Verdict = ToolVerdict.Approval, EffectiveArguments = Protected.Json("SECRET-2") }], default);
        const string exactLeft = """
            SELECT (SELECT count(*) FROM prism_agents.run_tool_calls WHERE tenant_id = $1 AND (arguments_redacted IS NOT NULL OR effective_arguments_redacted IS NOT NULL))
                 + (SELECT count(*) FROM prism_agents.run_steps WHERE tenant_id = $1 AND response_redacted IS NOT NULL)
            """;
        (await PostgresFixture.ScalarAsync(owner, exactLeft, tenant.Value)).Should().Be(2L, "the waiting call's exact forms are kept for its resumption");

        var ended = await stores.Runs.ProjectAsync(tenant, run.Id, new RunProjection
        {
            Status = RunStatus.Cancelled,
            Sequence = run.ProjectedSequence + 1,
            At = Make.Next(),
            End = new RunEnd { Reason = RunEndReason.ApprovalExpired, Status = RunStatus.Cancelled },
        }, default);

        ended.Should().BeTrue();
        var step = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        (step.Response.Response.GetProperty("text").GetString(), step.Calls[0].Arguments.GetProperty("text").GetString(), step.Calls[0].EffectiveArguments!.Value.GetProperty("text").GetString())
            .Should().Be(("call [redacted]", "[redacted]-1", "[redacted]-2"));
        (await PostgresFixture.ScalarAsync(owner, exactLeft, tenant.Value)).Should().Be(0L, "nothing exact is left once the run has ended");
    }

    [Fact]
    public async Task A_response_recorded_first_by_another_segment_keeps_its_own_redacted_form()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, new DevelopmentKeyProvider(new byte[32]), new Masking());
        var tenant = Make.Tenant("race");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Protected.Json("first SECRET") }, [Make.Call("c1") with { Arguments = Protected.Json("SECRET-a") }], default);
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Protected.Json("second SECRET") }, [Make.Call("c1") with { Arguments = Protected.Json("SECRET-b") }], default);
        await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default);
        await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result(), Make.Audit("c1"), default);
        await stores.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("h", run.Id, 0), default);

        var step = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        (step.Response.Response.GetProperty("text").GetString(), step.Calls[0].Arguments.GetProperty("text").GetString()).Should().Be(("first [redacted]", "[redacted]-a"));
    }

    [Fact]
    public async Task With_the_lossy_resume_nothing_exact_is_kept_and_without_a_key_provider_nothing_is_encrypted()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, keys: null, new Masking(), lossy: true);
        var tenant = Make.Tenant("lossy");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response() with { Response = Protected.Json($"call {Protected.Marker} SECRET") },
            [Make.Call("c1") with { Arguments = Protected.Json("SECRET-1") }], default);

        var step = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;
        step.Calls[0].Arguments.GetProperty("text").GetString().Should().Be("[redacted]-1");
        (await Protected.ScanAsync(owner, "SECRET")).Should().BeEmpty();
        (await Protected.ScanAsync(owner)).Should().Contain("run_steps.response", "with no key provider, content is redacted but not encrypted");
    }

    [Fact]
    public async Task A_redactor_that_throws_stores_nothing()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = Protected.Stores(app, keys: null, new Throwing());
        var tenant = Make.Tenant("fails");
        var create = () => stores.Runs.CreateAsync(tenant, Make.Run(), default).AsTask();
        (await create.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RedactionFailed);
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM prism_agents.runs WHERE tenant_id = $1", tenant.Value)).Should().Be(0L);
    }

    private sealed class Masking : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text.Replace("SECRET", "[redacted]", StringComparison.Ordinal);
    }

    private sealed class Throwing : IRedactor
    {
        public string Redact(string text, RedactionContext context) => throw new InvalidOperationException("down");
    }
}

/// <summary>WP-3.9: <c>TCK-STORE</c> on the PostgreSQL stores with every content column encrypted: encryption changes nothing a store returns.</summary>
public sealed class EncryptedPostgreSqlStoreFixture(PostgresFixture db) : IStoreFixture, IAsyncDisposable
{
    private readonly PostgreSqlStores _stores = Protected.Stores(db.AppConnectionString, new DevelopmentKeyProvider(new byte[32]));

    public ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct) =>
        ValueTask.FromResult(new StoreSet(_stores.Runs, _stores.Journal, _stores.Sessions, _stores.Tenants, _stores.Audit, _stores.Files) { ContextItems = _stores.ContextItems, Data = _stores.Data });

    public ValueTask DisposeAsync() => _stores.DisposeAsync();
}

[Trait("Category", "Conformance")]
public sealed class EncryptedPostgreSqlRunStoreConformance(PostgresFixture db) : RunStoreConformanceTests<EncryptedPostgreSqlStoreFixture>(new EncryptedPostgreSqlStoreFixture(db));

[Trait("Category", "Conformance")]
public sealed class EncryptedPostgreSqlStepJournalConformance(PostgresFixture db) : StepJournalConformanceTests<EncryptedPostgreSqlStoreFixture>(new EncryptedPostgreSqlStoreFixture(db));

[Trait("Category", "Conformance")]
public sealed class EncryptedPostgreSqlSessionStoreConformance(PostgresFixture db) : SessionStoreConformanceTests<EncryptedPostgreSqlStoreFixture>(new EncryptedPostgreSqlStoreFixture(db));

[Trait("Category", "Conformance")]
public sealed class EncryptedPostgreSqlContextItemStoreConformance(PostgresFixture db) : ContextItemStoreConformanceTests<EncryptedPostgreSqlStoreFixture>(new EncryptedPostgreSqlStoreFixture(db));

[Trait("Category", "Conformance")]
public sealed class EncryptedPostgreSqlFileStoreConformance(PostgresFixture db) : FileStoreConformanceTests<EncryptedPostgreSqlStoreFixture>(new EncryptedPostgreSqlStoreFixture(db));

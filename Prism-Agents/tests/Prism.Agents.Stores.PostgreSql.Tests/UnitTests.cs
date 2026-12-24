using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Stores.PostgreSql.Tests;

/// <summary>WP-3.1: <c>Prism:Agents:Stores:PostgreSql</c> is read from configuration and validated with every error and its fix.</summary>
[Trait("Category", "Unit")]
public sealed class OptionsValidationTests
{
    private const string Secure = "Host=db;Database=agents;Username=app;Password=p;SSL Mode=VerifyFull";

    [Fact]
    public void A_secure_connection_string_is_valid()
    {
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure }).Should().BeEmpty();
        Validate(new PostgreSqlStoreOptions { ConnectionString = "Host=db;SSL Mode=Disable", AllowInsecureTransport = true }).Should().BeEmpty();
    }

    public static TheoryData<string, string> Invalid => new()
    {
        { "missing", "ConnectionString: It is not set." },
        { "insecure", "does not ask for TLS with verification of the server (SSL Mode is Prefer)" },
        { "unreadable", "It cannot be read" },
        { "timeout", "CommandTimeout: It is 00:00:00." },
        { "min", "MinServerVersion: It is 14, below 15" },
        { "max", "MaxServerVersion: It is 15, below MinServerVersion (16)" },
        { "tenant", "TenantConnectionStrings:bad tenant: 'bad tenant' is not a tenant identifier." },
        { "tenant-empty", "TenantConnectionStrings:t1: It is empty." },
        { "tenant-insecure", "TenantConnectionStrings:t2: It does not ask for TLS" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Each_wrong_setting_is_named_with_its_fix(string flaw, string message)
    {
        var options = new PostgreSqlStoreOptions { ConnectionString = Secure };
        switch (flaw)
        {
            case "missing":
                options.ConnectionString = null;
                break;
            case "insecure":
                options.ConnectionString = "Host=db";
                break;
            case "unreadable":
                options.ConnectionString = "Host=db;Nonsense Key=1";
                break;
            case "timeout":
                options.CommandTimeout = TimeSpan.Zero;
                break;
            case "min":
                options.MinServerVersion = 14;
                break;
            case "max":
                (options.MinServerVersion, options.MaxServerVersion) = (16, 15);
                break;
            case "tenant":
                options.TenantConnectionStrings["bad tenant"] = Secure;
                break;
            case "tenant-empty":
                options.TenantConnectionStrings["t1"] = " ";
                break;
            default:
                options.TenantConnectionStrings["t2"] = "Host=other";
                break;
        }

        var errors = Validate(options);
        errors.Should().ContainSingle().Which.Should().Contain(message).And.StartWith(PostgreSqlStoreOptions.SectionName);
    }

    [Fact]
    public void A_host_that_registers_its_own_resolver_needs_no_connection_string()
    {
        new PostgreSqlStoreOptionsValidator(hostResolver: true).Validate(null, new PostgreSqlStoreOptions()).Succeeded.Should().BeTrue();
        new PostgreSqlStoreOptionsValidator().Validate(null, new PostgreSqlStoreOptions()).Failed.Should().BeTrue();
    }

    [Fact]
    public void The_section_is_read_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Stores:PostgreSql:ConnectionString"] = Secure,
            ["Prism:Agents:Stores:PostgreSql:TenantConnectionStrings:acme"] = Secure + ";Database=acme",
            ["Prism:Agents:Stores:PostgreSql:RequireTenantDatabase"] = "true",
            ["Prism:Agents:Stores:PostgreSql:CommandTimeout"] = "00:00:30",
            ["Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"] = "true",
            ["Prism:Agents:Stores:PostgreSql:MinServerVersion"] = "16",
            ["Prism:Agents:Stores:PostgreSql:MaxServerVersion"] = "17",
        }).Build();
        var options = new PostgreSqlStoreOptions();
        options.Bind(configuration);
        (options.ConnectionString, options.TenantConnectionStrings["acme"], options.RequireTenantDatabase, options.CommandTimeout, options.AllowInsecureTransport,
            options.MinServerVersion, options.MaxServerVersion).Should().Be((Secure, Secure + ";Database=acme", true, TimeSpan.FromSeconds(30), true, 16, 17));
        var empty = new PostgreSqlStoreOptions();
        empty.Bind(new ConfigurationBuilder().Build());
        (empty.CommandTimeout, empty.MinServerVersion, empty.MaxServerVersion).Should().Be((TimeSpan.FromSeconds(15), 15, 18));
    }

    [Fact]
    public void A_value_that_cannot_be_read_names_its_setting()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Agents:Stores:PostgreSql:CommandTimeout"] = "soon" }).Build();
        var bind = () => new PostgreSqlStoreOptions().Bind(configuration);
        bind.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Setting.Should().Be("Prism:Agents:Stores:PostgreSql:CommandTimeout");
    }

    private static List<string> Validate(PostgreSqlStoreOptions options) => [.. new PostgreSqlStoreOptionsValidator().Collect(options).Select(e => e.ToString())];
}

/// <summary>WP-3.1: the embedded migration set (ADR-008): named and ordered, checksummed over its text with line feeds, with the four policies of every
/// tenant-owned table in the script that creates it, and a check that finds what a minor release may not hold.</summary>
[Trait("Category", "Unit")]
public sealed partial class MigrationScriptTests
{
    [Fact]
    public void The_set_is_named_ordered_and_checksummed()
    {
        var scripts = MigrationRunner.Scripts();
        scripts.Should().NotBeEmpty();
        scripts.Select(s => s.Number).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        scripts[0].Name.Should().Be("V0001__baseline.sql");
        scripts.Should().OnlyContain(s => s.Checksum == Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s.Sql))) && !s.Sql.Contains('\r'));
        MigrationRunner.Scripts().Select(s => s.Checksum).Should().Equal(scripts.Select(s => s.Checksum), "the checksum does not depend on the reading");
    }

    [Fact]
    public void Every_tenant_owned_table_has_its_policies_in_the_script_that_creates_it()
    {
        foreach (var script in MigrationRunner.Scripts())
        {
            foreach (Match table in CreateTable().Matches(script.Sql))
            {
                var name = table.Groups["name"].Value;
                var body = table.Groups["body"].Value;
                if (body.Contains("tenant_id", StringComparison.Ordinal) && !name.EndsWith("_default", StringComparison.Ordinal))
                {
                    script.Sql.Should().Contain($"SELECT prism_agents.enable_tenant_policies('{name}');", $"{script.Name} creates {name} and its policies together (rule 5 of the plan)");
                    body.Should().MatchRegex(@"tenant_id\s+text COLLATE ""C"" NOT NULL CHECK \(tenant_id <> ''\)", $"{name} names its tenant as design 02, section 2 says");
                }
            }
        }
    }

    [Fact]
    public void The_baseline_has_the_tables_of_design_02()
    {
        var tables = CreateTable().Matches(MigrationRunner.Scripts()[0].Sql).Select(m => m.Groups["name"].Value).Where(t => !t.EndsWith("_default", StringComparison.Ordinal)).ToList();
        tables.Should().BeEquivalentTo(
        [
            "tenants", "tenant_settings", "tenant_quotas", "quota_usage", "agent_versions", "sessions", "session_messages", "runs", "run_steps", "run_tool_calls",
            "run_context_items", "audit_records", "audit_heads", "files", "file_chunks", "operations", "schema_info", "schema_history",
        ]);
    }

    [Theory]
    [InlineData("DROP TABLE prism_agents.runs;", "DROP TABLE prism_agents.runs")]
    [InlineData("ALTER TABLE prism_agents.runs DROP COLUMN cost;", "DROP COLUMN cost")]
    [InlineData("ALTER TABLE prism_agents.runs RENAME COLUMN cost TO price;", "RENAME COLUMN cost TO price")]
    [InlineData("ALTER TABLE prism_agents.runs ALTER COLUMN cost TYPE text;", "ALTER COLUMN cost TYPE text")]
    [InlineData("ALTER TABLE prism_agents.runs NO FORCE ROW LEVEL SECURITY;", "NO FORCE ROW LEVEL SECURITY")]
    [InlineData("DROP POLICY tenant_select ON prism_agents.runs;", "DROP POLICY tenant_select ON prism_agents.runs")]
    [InlineData("TRUNCATE prism_agents.runs;", "TRUNCATE prism_agents.runs")]
    public void A_script_that_removes_or_weakens_is_found(string sql, string found)
    {
        MigrationRunner.FindDestructive(new MigrationScript(2, "V0002__change.sql", "-- DROP TABLE in a comment is not a statement\n" + sql, "x")).Should().Equal(found);
    }

    [Fact]
    public void A_script_that_only_adds_passes_and_so_does_every_script_after_the_baseline()
    {
        MigrationRunner.FindDestructive(new MigrationScript(2, "V0002__add.sql", "ALTER TABLE prism_agents.runs ADD COLUMN note text;\nCREATE INDEX x ON prism_agents.runs (tenant_id, note);", "x"))
            .Should().BeEmpty();
        MigrationRunner.Scripts().Skip(1).SelectMany(MigrationRunner.FindDestructive).Should().BeEmpty("a minor release only adds (design 02, section 8)");
    }

    [GeneratedRegex(@"CREATE TABLE prism_agents\.(?<name>[a-z_]+) (?:\((?<body>.*?)\n\)|PARTITION OF)", RegexOptions.Singleline)]
    private static partial Regex CreateTable();
}

/// <summary>WP-3.2: the forms the stores write: enumerations, times, envelopes, cursors and the JSON of structured columns.</summary>
[Trait("Category", "Unit")]
public sealed class WireTests
{
    [Fact]
    public void Enumerations_are_stored_by_their_snake_case_names_and_read_back()
    {
        (Wire.Name(RunStatus.WaitingForApproval), Wire.Name(ToolRisk.ReadOnly), Wire.Name(ToolCallOrigin.Delegate), Wire.Name(RunEndReason.AgentVersionUnavailable))
            .Should().Be(("waiting_for_approval", "read_only", "delegate", "agent_version_unavailable"));
        foreach (var status in Enum.GetValues<RunStatus>())
        {
            Wire.Parse<RunStatus>(Wire.Name(status)).Should().Be(status);
        }

        Wire.Name((RunStatus?)null).Should().BeNull();
        var unknown = () => Wire.Parse<RunStatus>("lost");
        unknown.Should().Throw<InvalidDataException>().WithMessage("*lost*RunStatus*");
        var undefined = () => Wire.Name((RunStatus)99);
        undefined.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Times_are_kept_in_utc_to_the_microsecond()
    {
        var at = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(2)).AddTicks(1234567);
        Wire.Micro(at).Should().Be(new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero).AddTicks(1234560));
        Wire.Utc(at).Kind.Should().Be(DateTimeKind.Utc);
        Wire.Utc((DateTimeOffset?)null).Should().Be(DBNull.Value);
        Wire.At(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Unspecified)).Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void An_empty_tenant_is_refused()
    {
        var empty = () => Wire.Tenant(default);
        empty.Should().Throw<ArgumentException>().WithMessage("*TEN-3*");
    }

    [Fact]
    public async Task A_content_envelope_round_trips_its_json_exactly_and_hashes_the_text()
    {
        var value = JsonElement.Parse("""{"z": 1, "a": "é"}""");
        var binding = Bind.Response(new TenantId("acme"), "run-1", 0);
        var (envelope, sha) = Sealed.Of(null, binding, value);
        (envelope[0], envelope[1]).Should().Be(((byte)1, (byte)0));
        (await ContentProtector.None.OpenJsonAsync(binding, envelope, default)).GetRawText().Should().Be(value.GetRawText(), "the text keeps its order and spacing, which jsonb would not");
        sha.Should().Equal(SHA256.HashData(Encoding.UTF8.GetBytes(value.GetRawText())));
    }

    [Theory]
    [InlineData(new byte[0], "format none")]
    [InlineData(new byte[] { 2, 0, 0x7b, 0x7d }, "format 2")]
    [InlineData(new byte[] { 1, 1, 0x7b, 0x7d }, "flags 01")]
    public async Task An_envelope_this_release_cannot_read_is_refused(byte[] envelope, string named)
    {
        var read = () => ContentProtector.None.OpenJsonAsync(Bind.Output(new TenantId("acme"), "run-1"), envelope, default).AsTask();
        (await read.Should().ThrowAsync<AgentException>().WithMessage($"*{named}*")).Which.Error.Code.Should().Be(AgentErrorCodes.ContentCorrupt);
    }

    [Fact]
    public void Each_content_column_is_bound_to_its_row_and_a_message_to_its_place()
    {
        var acme = new TenantId("acme");
        Bind.Arguments(acme, "r", 2, "c").Should().Be(new ContentBinding(acme, "run_tool_calls", "arguments", "r/2/c"));
        Bind.Message(acme, "s", "r", 1, 3, null).Key.Should().Be("run:r/1/3");
        Bind.Message(acme, "s", "r", null, 0, null).Key.Should().Be("run:r/-/0");
        Bind.Message(acme, "s", null, null, 0, 7).Key.Should().Be("seq:s/7");
        var orphan = () => Bind.Message(acme, "s", null, null, 0, null);
        orphan.Should().Throw<InvalidOperationException>();
        Bind.Chunk(acme, "f", 4).Should().Be(new ContentBinding(acme, "file_chunks", "data", "f/4"));
    }

    [Fact]
    public void A_cursor_names_the_last_record_and_a_foreign_one_is_refused()
    {
        var at = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        Cursor.Decode(Cursor.Encode(at, "run-1")).Should().Be((at, "run-1", (string?)null));
        Cursor.Decode(Cursor.Encode(at, "run|1", "acme"), withTenant: true).Should().Be((at, "run|1", "acme"));
        foreach (var bad in new[] { "not base64!", Convert.ToBase64String("12"u8.ToArray()), Convert.ToBase64String("x|y"u8.ToArray()) })
        {
            var decode = () => Cursor.Decode(bad);
            decode.Should().Throw<ArgumentException>().WithMessage("The cursor is not one this store wrote.*");
        }

        Cursor.Limit(1).Should().Be(1);
        var zero = () => Cursor.Limit(0);
        var big = () => Cursor.Limit(Page<RunRecord>.MaxSize + 1);
        zero.Should().Throw<ArgumentOutOfRangeException>();
        big.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Limits_settings_and_errors_round_trip_through_their_json()
    {
        var limits = RunLimits.Default with { MaxCost = 1.25m, MaxActiveTime = TimeSpan.FromMinutes(3) };
        StoreJson.Read<RunLimits>(StoreJson.Write(limits)).Should().Be(limits);
        StoreJson.Write(limits).Should().Contain("\"max_active_time\"");
        var settings = new TenantSettings { LimitCeiling = limits, Tools = new ToolPolicy { Allowed = ["find_order"], MaxRisk = ToolRisk.StateChanging } };
        StoreJson.Read<TenantSettings>(StoreJson.Write(settings)).Should().Be(settings);
        var error = new AgentError("run.cancelled", ErrorKind.Cancelled, "Cancelled.", false, TimeSpan.FromSeconds(3), new Dictionary<string, object?> { ["by"] = "user" });
        var read = StoreJson.ReadError(StoreJson.WriteError(error))!;
        (read.Code, read.Kind, read.Message, read.Retryable, read.RetryAfter, read.Metadata!["by"]!.ToString()).Should()
            .Be((error.Code, error.Kind, error.Message, false, TimeSpan.FromSeconds(3), "user"));
        StoreJson.WriteError(null).Should().BeNull();
        StoreJson.ReadError(null).Should().BeNull();
        var empty = () => StoreJson.Read<RunLimits>("null");
        empty.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void Details_are_canonical_with_their_keys_in_ordinal_order()
    {
        StoreJson.Canonical(new Dictionary<string, string> { ["b"] = "2", ["a"] = "1", ["B"] = "3" }).Should().Be("""{"B":"3","a":"1","b":"2"}""");
        StoreJson.ReadDetails("""{"a":"1"}""").Should().Equal(new Dictionary<string, string> { ["a"] = "1" });
    }

    [Fact]
    public void A_run_output_holds_its_text_and_its_structured_value()
    {
        var acme = new TenantId("acme");
        Rows.Output(ContentProtector.None, null, acme, "run-1", null).Should().Be(((byte[]?)null, (byte[]?)null));
        Rows.Output(ContentProtector.None, null, acme, "run-1", new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed }).Envelope.Should().BeNull();
        var (envelope, sha) = Rows.Output(ContentProtector.None, null, acme, "run-1", new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = "done" });
        ContentEnvelope.Unwrap(envelope!).Length.Should().BePositive();
        JsonDocument.Parse(ContentEnvelope.Unwrap(envelope!)).RootElement.GetProperty("text").GetString().Should().Be("done");
        sha.Should().HaveCount(32);
    }

    [Fact]
    public void A_call_of_the_schema_casts_each_argument()
    {
        Rows.Call("lock_run", "text", "text").Should().Be("SELECT * FROM prism_agents.lock_run($1::text, $2::text)");
        Rows.Array(NpgsqlTypes.NpgsqlDbType.Text, new string?[] { null }).NpgsqlDbType.Should().Be(NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text);
        Rows.Typed(NpgsqlTypes.NpgsqlDbType.Bytea, null).Value.Should().Be(DBNull.Value);
        Rows.Messages([], ContentProtector.None, null, new TenantId("acme"), "s", null).Should().HaveCount(Rows.MessageTypes.Length);
    }
}

/// <summary>WP-3.2 (the verifier's half of design 09, section 8.2): the hash of an audit record is the SHA-256 of its fields joined by U+001F, and a
/// changed field changes it.</summary>
[Trait("Category", "Unit")]
public sealed class AuditChainTests
{
    private static readonly AuditRecord Record = new()
    {
        Tenant = new TenantId("acme"),
        Sequence = 2,
        Id = "0190a5e4-7c1d-7b3e-8f00-1a2b3c4d5e6f",
        ActorKind = "agent",
        ActorId = "support",
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = "c1",
        Outcome = "succeeded",
        Run = new RunId("run-1"),
        Details = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
        At = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero),
        PrevHash = "ab",
        Hash = string.Empty,
    };

    [Fact]
    public void The_hash_follows_the_published_rule()
    {
        var text = string.Join('\u001f', "ab", "acme", "2", Record.At.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture), "agent", "support", "tool.call",
            "tool", "c1", "succeeded", "run-1", "", """{"a":"1","b":"2"}""");
        AuditChain.Hash(Record).Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }

    [Fact]
    public void A_changed_field_changes_the_hash()
    {
        var hash = AuditChain.Hash(Record);
        AuditChain.Hash(Record with { Outcome = "failed" }).Should().NotBe(hash);
        AuditChain.Hash(Record with { PrevHash = "cd" }).Should().NotBe(hash);
        AuditChain.Hash(Record with { Details = new Dictionary<string, string> { ["a"] = "1" } }).Should().NotBe(hash);
        AuditChain.Hash(Record with { Run = null, TraceId = "t" }).Should().NotBe(hash);
    }

    [Fact]
    public void A_draft_is_kept_to_the_microsecond_with_canonical_details()
    {
        var draft = new AuditRecordDraft { ActorKind = "a", ActorId = "b", Action = "c", TargetKind = "d", TargetId = "e", Outcome = "f", At = Record.At.AddTicks(7), Details = Record.Details };
        var kept = PostgreSqlAuditStore.Draft(draft);
        (kept.At, kept.Details, Guid.Parse(kept.Id).Version).Should().Be((Record.At, """{"a":"1","b":"2"}""", 7));
    }
}

/// <summary>WP-3.1: which schema versions the start-up check accepts (design 02, section 8).</summary>
[Trait("Category", "Unit")]
public sealed class SchemaVersionTests
{
    [Theory]
    [InlineData(null, "no schema")]
    [InlineData("0.9", "older")]
    [InlineData("1", null)]
    [InlineData("1.0", null)]
    [InlineData("1.4", null)]
    [InlineData("2.0", "another major version")]
    public void A_schema_version_is_accepted_or_refused(string? version, string? refusal)
    {
        var problem = SchemaGuard.Problem(version);
        if (refusal is null)
        {
            problem.Should().BeNull();
        }
        else
        {
            problem.Should().Contain(refusal);
        }
    }
}

/// <summary>WP-3.2: the default connection resolver keeps one data source per database, places a tenant in its own database where one is named, and
/// refuses a tenant without one where that is required (TEN-12).</summary>
[Trait("Category", "Unit")]
public sealed class TenantConnectionResolverTests
{
    private const string Shared = "Host=shared;Database=agents";
    private const string Own = "Host=own;Database=acme";

    [Fact]
    public async Task A_tenant_gets_its_own_database_or_the_shared_one_always_the_same_source()
    {
        await using var resolver = new DefaultTenantConnectionResolver(new PostgreSqlStoreOptions
        {
            ConnectionString = Shared,
            TenantConnectionStrings = { ["acme"] = Own, ["globex"] = Own, ["initech"] = Shared },
        });
        var acme = await resolver.ResolveAsync(new TenantId("acme"), default);
        acme.ConnectionString.Should().Contain("own");
        (await resolver.ResolveAsync(new TenantId("acme"), default)).Should().BeSameAs(acme);
        (await resolver.ResolveAsync(new TenantId("globex"), default)).Should().BeSameAs(acme, "tenants that name one database share its data source");
        (await resolver.ResolveAsync(new TenantId("other"), default)).Should().BeSameAs(resolver.SharedDatabase);
        (await resolver.ResolveAsync(new TenantId("initech"), default)).Should().BeSameAs(resolver.SharedDatabase);
        (await resolver.ListDatabasesAsync(default)).Should().Equal(resolver.SharedDatabase, acme);
    }

    [Fact]
    public async Task A_tenant_without_a_database_is_refused_where_one_is_required()
    {
        using var resolver = new DefaultTenantConnectionResolver(new PostgreSqlStoreOptions { ConnectionString = Shared, RequireTenantDatabase = true, TenantConnectionStrings = { ["acme"] = Own } });
        (await resolver.ResolveAsync(new TenantId("acme"), default)).ConnectionString.Should().Contain("own");
        var other = () => resolver.ResolveAsync(new TenantId("other"), default).AsTask();
        (await other.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("'other'").And.Contain("RequireTenantDatabase");
    }

    [Fact]
    public void A_resolver_needs_the_shared_database()
    {
        var create = () => new DefaultTenantConnectionResolver(new PostgreSqlStoreOptions());
        create.Should().Throw<ArgumentException>().WithMessage("*ConnectionString*");
    }

    [Fact]
    public async Task A_resolver_that_returns_another_drivers_source_is_refused()
    {
        var foreign = Substitute.For<System.Data.Common.DbDataSource>();
        var resolver = Substitute.For<ITenantConnectionResolver>();
        resolver.ResolveAsync(default, default).ReturnsForAnyArgs(ValueTask.FromResult(foreign));
        await using var stores = new PostgreSqlStores(resolver, new PostgreSqlStoreOptions(), TimeProvider.System);
        var get = () => stores.Runs.GetAsync(new TenantId("acme"), new RunId("r"), default).AsTask();
        (await get.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("NpgsqlDataSource");
    }
}

/// <summary>WP-3.2: a driver's failure never escapes a store: each becomes a port exception (design 03, section 4), and the errors the schema's
/// functions raise become the contract's.</summary>
[Trait("Category", "Unit")]
public sealed class FailureMappingTests
{
    [Fact]
    public void The_schemas_refusals_become_the_contracts_exceptions()
    {
        PostgreSqlDatabase.Map(Postgres("PA409", "out of sequence")).Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("out of sequence");
        PostgreSqlDatabase.Map(Postgres("PA404", "no run")).Should().BeOfType<InvalidOperationException>();
        PostgreSqlDatabase.Map(Postgres("PA412", "stale")).Should().BeOfType<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.SettingsVersionConflict);
    }

    [Fact]
    public void A_failure_of_the_database_is_a_port_exception_that_says_whether_a_retry_can_succeed()
    {
        PostgreSqlDatabase.Map(new TimeoutException()).Should().BeOfType<TimeoutPortException>();
        PostgreSqlDatabase.Map(new NpgsqlException("timeout", new TimeoutException())).Should().BeOfType<TimeoutPortException>();
        PostgreSqlDatabase.Map(new System.Net.Sockets.SocketException()).Should().BeOfType<TransientPortException>();
        PostgreSqlDatabase.Map(Postgres("40001", "serialization")).Should().BeOfType<TransientPortException>("a serialization failure can pass");
        PostgreSqlDatabase.Map(Postgres("42501", "permission denied")).Should().BeOfType<PermanentPortException>().Which.Message.Should().Contain("42501");
        PostgreSqlDatabase.Map(new NpgsqlException("broken")).Should().BeOfType<PermanentPortException>();
    }

    private static PostgresException Postgres(string state, string message) => new(message, "ERROR", "ERROR", state);
}

/// <summary>WP-3.2: <c>AddPostgreSqlStores</c> replaces every in-memory store, registers its check first among the hosted services, and lets a host's
/// own connection resolver win.</summary>
[Trait("Category", "Unit")]
public sealed class CompositionTests
{
    [Fact]
    public void Every_store_is_the_PostgreSQL_one_and_the_schema_check_runs_first()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddPostgreSqlStores(configure: o => o.ConnectionString = "Host=db;SSL Mode=VerifyFull");
        services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType).First().Should().Be<SchemaGuard>();
        foreach (var store in new[] { typeof(IRunStore), typeof(IStepJournal), typeof(ISessionStore), typeof(ITenantStore), typeof(IAuditStore), typeof(IFileStore), typeof(IAgentVersionStore), typeof(IManagementReader) })
        {
            services.Where(d => d.ServiceType == store).Should().ContainSingle($"{store.Name} is replaced, not added");
        }

        using var provider = services.BuildServiceProvider();
        var stores = provider.GetRequiredService<PostgreSqlStores>();
        provider.GetRequiredService<IRunStore>().Should().BeSameAs(stores.Runs);
        provider.GetRequiredService<IStepJournal>().Descriptor.Should().Be(new StoreDescriptor("postgresql", Durable: true));
        provider.GetRequiredService<IManagementReader>().Should().BeSameAs(stores.Management);
        provider.GetRequiredService<ITenantConnectionResolver>().Should().BeOfType<DefaultTenantConnectionResolver>();
    }

    [Fact]
    public void Calling_it_twice_registers_one_check()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().AddPostgreSqlStores().AddPostgreSqlStores();
        services.Count(d => d.ImplementationType == typeof(SchemaGuard)).Should().Be(1);
    }

    [Fact]
    public void The_settings_come_from_the_hosts_configuration_and_are_validated()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Agents:Stores:PostgreSql:ConnectionString"] = "Host=db" }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddPrismAgents().AddPostgreSqlStores();
        using var provider = services.BuildServiceProvider();
        var read = () => provider.GetRequiredService<IOptions<PostgreSqlStoreOptions>>().Value;
        read.Should().Throw<OptionsValidationException>().WithMessage("*SSL Mode*");
    }

    [Fact]
    public void A_hosts_own_resolver_wins_and_needs_no_connection_string()
    {
        var mine = Substitute.For<ITenantConnectionResolver>();
        var services = new ServiceCollection();
        services.AddSingleton(mine);
        services.AddPrismAgents().AddPostgreSqlStores(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ITenantConnectionResolver>().Should().BeSameAs(mine);
        provider.GetRequiredService<IOptions<PostgreSqlStoreOptions>>().Value.ConnectionString.Should().BeNull();
        provider.GetRequiredService<PostgreSqlStores>().Connections.Should().BeSameAs(mine);
    }

    [Fact]
    public async Task The_check_runs_in_the_first_phase_of_the_start_and_nowhere_else()
    {
        var resolver = Substitute.For<ITenantConnectionResolver>();
        resolver.ListDatabasesAsync(default).ReturnsForAnyArgs(ValueTask.FromResult<IReadOnlyList<System.Data.Common.DbDataSource>>([]));
        var guard = new SchemaGuard(resolver, Options.Create(new PostgreSqlStoreOptions()));
        await guard.StartingAsync(default);
        await guard.StartAsync(default);
        await guard.StartedAsync(default);
        await guard.StoppingAsync(default);
        await guard.StopAsync(default);
        await guard.StoppedAsync(default);
        await resolver.ReceivedWithAnyArgs(1).ListDatabasesAsync(default);
    }

    [Fact]
    public async Task Stores_made_from_a_connection_string_own_their_resolver()
    {
        var stores = PostgreSqlStores.Create("Host=db;Database=agents;SSL Mode=VerifyFull", configure: o => o.CommandTimeout = TimeSpan.FromSeconds(3));
        stores.Connections.Should().BeOfType<DefaultTenantConnectionResolver>();
        (stores.Runs.Descriptor, stores.Journal.Descriptor, stores.Sessions.Descriptor, stores.Tenants.Descriptor, stores.Audit.Descriptor, stores.Files.Descriptor)
            .Should().Be((PostgreSqlStores.Descriptor, PostgreSqlStores.Descriptor, PostgreSqlStores.Descriptor, PostgreSqlStores.Descriptor, PostgreSqlStores.Descriptor, PostgreSqlStores.Descriptor));
        PostgreSqlStores.MeterName.Should().Be("Prism.Agents.Stores.PostgreSql");
        await stores.DisposeAsync();
        var create = () => PostgreSqlStores.Create(" ");
        create.Should().Throw<ArgumentException>();
    }
}

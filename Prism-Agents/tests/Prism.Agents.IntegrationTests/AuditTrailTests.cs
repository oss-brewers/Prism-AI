using System.Security.Claims;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Agents.Audit;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.8, <c>AuditChainTests</c> (design 09, section 8.2; SEC-14): on PostgreSQL, records chain in order, concurrent appends of one
/// tenant keep one unbroken chain, two tenants' chains are independent, a range verifies, and a purge leaves an anchor from which the chain still
/// verifies and to which the next append links.</summary>
[Trait("Category", "Integration")]
public sealed class AuditChainTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Records_chain_in_order_and_a_range_verifies()
    {
        var tenant = AuditFixtures.NewTenant();
        var records = await AuditFixtures.AppendAsync(db.Stores.PostgreSql.Audit, tenant, 6);
        records.Select(r => r.Sequence).Should().Equal(1, 2, 3, 4, 5, 6);
        records.Zip(records.Skip(1)).Should().OnlyContain(p => p.Second.PrevHash == p.First.Hash);
        records[0].PrevHash.Should().BeEmpty();
        (await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 6));
        (await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, new AuditRange { FromSequence = 3, ToSequence = 5 }, Ct)).Should().Be(new AuditVerification(true, 3));
    }

    [Fact]
    public async Task Concurrent_appends_of_one_tenant_keep_one_unbroken_chain_and_two_tenants_chains_are_independent()
    {
        var first = AuditFixtures.NewTenant();
        var second = AuditFixtures.NewTenant();
        await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(async () =>
            await db.Stores.PostgreSql.Audit.AppendAsync(i % 3 == 0 ? second : first, AuditFixtures.Draft($"call-{i}", DateTimeOffset.UtcNow), Ct), Ct)));

        var a = await db.Stores.PostgreSql.Audit.ReadAsync(first, AuditRange.All, Ct).ToListAsync(Ct);
        var b = await db.Stores.PostgreSql.Audit.ReadAsync(second, AuditRange.All, Ct).ToListAsync(Ct);
        a.Select(r => r.Sequence).Should().Equal(Enumerable.Range(1, 40).Select(i => (long)i));
        b.Select(r => r.Sequence).Should().Equal(Enumerable.Range(1, 20).Select(i => (long)i));
        (await db.Stores.PostgreSql.Audit.VerifyAsync(first, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 40));
        (await db.Stores.PostgreSql.Audit.VerifyAsync(second, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 20));
        b[0].PrevHash.Should().BeEmpty("each tenant's chain starts on its own");
    }

    [Fact]
    public async Task A_purge_leaves_an_anchor_from_which_the_chain_verifies_and_the_next_append_links_to_the_head()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        var acme = AuditFixtures.NewTenant();
        var globex = AuditFixtures.NewTenant();
        var old = new DateTimeOffset(2024, 1, 10, 8, 0, 0, TimeSpan.Zero);
        var olds = await AuditFixtures.AppendAsync(stores.Audit, acme, 3, old);
        var recent = await AuditFixtures.AppendAsync(stores.Audit, acme, 2, new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero));
        await AuditFixtures.AppendAsync(stores.Audit, globex, 2, old);

        var summary = await PostgreSqlAuditMaintenance.PurgeAsync(owner, new DateTimeOffset(2024, 3, 17, 0, 0, 0, TimeSpan.Zero), acme, allowInsecureTransport: true, Ct);

        summary.Cutoff.Should().Be(new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.Zero), "a purge removes whole months");
        summary.Tenants.Should().Equal(new AuditPurgeResult(acme, 3, olds[2].Hash, 3));
        summary.PartitionsDropped.Should().BeEmpty("a purge of one tenant deletes its rows and drops nothing");
        (await stores.Audit.ReadAsync(acme, AuditRange.All, Ct).ToListAsync(Ct)).Select(r => r.Sequence).Should().Equal(4, 5);
        (await stores.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 2), "verification starts from the anchor");
        (await stores.Audit.VerifyAsync(acme, new AuditRange { FromSequence = 5 }, Ct)).Should().Be(new AuditVerification(true, 1));
        (await stores.Audit.ReadAsync(globex, AuditRange.All, Ct).ToListAsync(Ct)).Should().HaveCount(2, "another tenant's records are not touched");

        var next = await stores.Audit.AppendAsync(acme, AuditFixtures.Draft("after", DateTimeOffset.UtcNow), Ct);
        (next.Sequence, next.PrevHash).Should().Be((6L, recent[1].Hash));
        (await stores.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 3));
        (await PostgreSqlAuditMaintenance.PurgeAsync(owner, new DateTimeOffset(2024, 3, 17, 0, 0, 0, TimeSpan.Zero), acme, allowInsecureTransport: true, Ct)).Tenants.Should().BeEmpty("a second purge finds nothing older");
    }

    [Fact]
    public async Task A_purge_of_every_tenant_drops_the_months_it_emptied()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await PostgresFixture.ExecuteAsync(owner, "SET ROLE prism_agents_owner; SELECT prism_agents.ensure_audit_partitions('2024-01-01', 3)");
        await using var stores = PostgresFixture.StoresOver(app);
        var acme = AuditFixtures.NewTenant();
        var globex = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(stores.Audit, acme, 2, new DateTimeOffset(2024, 1, 5, 0, 0, 0, TimeSpan.Zero));
        await AuditFixtures.AppendAsync(stores.Audit, globex, 2, new DateTimeOffset(2024, 2, 5, 0, 0, 0, TimeSpan.Zero));
        await AuditFixtures.AppendAsync(stores.Audit, globex, 1, new DateTimeOffset(2024, 3, 5, 0, 0, 0, TimeSpan.Zero));

        var summary = await PostgreSqlAuditMaintenance.PurgeAsync(owner, new DateTimeOffset(2024, 3, 2, 0, 0, 0, TimeSpan.Zero), null, allowInsecureTransport: true, Ct);

        summary.Tenants.Select(t => (t.Tenant, t.AnchorSequence, t.Removed)).Should().BeEquivalentTo([(acme, 2L, 2L), (globex, 2L, 2L)]);
        summary.PartitionsDropped.Should().Equal("audit_records_y2024m01", "audit_records_y2024m02");
        (await PostgresFixture.ScalarAsync(owner, "SELECT count(*) FROM pg_class WHERE relname = 'audit_records_y2024m03'")).Should().Be(1L, "a month that still holds a record stays");
        (await stores.Audit.VerifyAsync(globex, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 1));
        (await stores.Audit.VerifyAsync(acme, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 0));
    }

    [Fact]
    public async Task The_runtime_role_cannot_purge()
    {
        var purge = async () => await PostgreSqlAuditMaintenance.PurgeAsync(db.AppConnectionString, DateTimeOffset.UtcNow, AuditFixtures.NewTenant(), allowInsecureTransport: true, Ct);
        (await purge.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
    }
}

/// <summary>WP-3.8, <c>AuditTamperTests</c> (design 09, section 8.2; SEC-14): the owner, which alone can change an audit record, changes a field,
/// deletes a record, inserts one and swaps two; verification finds each and names the first bad sequence. Prism-RAG's case of a changed field,
/// with the deleted, inserted and reordered cases added (WP-0.8's extraction record, section 6).</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class AuditTamperTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("outcome", "'forged'")]
    [InlineData("actor_id", "'mallory'")]
    [InlineData("target_id", "'other-tool'")]
    [InlineData("run_id", "'run-forged'")]
    [InlineData("details", "'{\"call\":\"forged\"}'::jsonb")]
    [InlineData("at", "at + interval '1 microsecond'")]
    public async Task A_changed_field_is_found_at_its_record(string column, string value)
    {
        var tenant = await ChainAsync();
        await OwnerAsync($"UPDATE prism_agents.audit_records SET {column} = {value} WHERE tenant_id = $1 AND sequence = 3", tenant.Value);
        await ExpectBrokenAsync(tenant, 3, "changed");
    }

    [Fact]
    public async Task A_deleted_record_is_found_by_its_sequence()
    {
        var tenant = await ChainAsync();
        await OwnerAsync("DELETE FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence = 3", tenant.Value);
        await ExpectBrokenAsync(tenant, 3, "missing");
    }

    [Fact]
    public async Task A_deleted_last_record_is_found_against_the_head()
    {
        var tenant = await ChainAsync();
        await OwnerAsync("DELETE FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence = 5", tenant.Value);
        var next = await db.Stores.PostgreSql.Audit.AppendAsync(tenant, AuditFixtures.Draft("next", DateTimeOffset.UtcNow), Ct);
        next.Sequence.Should().Be(6, "the head still knows the deleted record");
        await ExpectBrokenAsync(tenant, 5, "missing");
    }

    [Fact]
    public async Task A_deleted_last_record_is_found_against_the_head_before_another_is_appended()
    {
        // WP-9.4, finding R-2: the newest records cannot be removed unseen.
        var tenant = await ChainAsync();
        await OwnerAsync("DELETE FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence >= 4", tenant.Value);
        await ExpectBrokenAsync(tenant, 4, "missing");
        (await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, new AuditRange { FromSequence = 1, ToSequence = 3 }, Ct)).Intact.Should().BeTrue("a range below the head ends where it asks");
    }

    [Fact]
    public async Task The_runtime_role_cannot_move_the_anchor_of_a_chain()
    {
        // WP-9.4, finding R-2: the anchor, from which verification starts, is the owner's to write (purge_audit).
        var tenant = await ChainAsync();
        var move = async () => await PostgresFixture.ExecuteAsync(db.AppConnectionString,
            "UPDATE prism_agents.audit_heads SET anchor_sequence = 4, anchor_hash = '\\x00'::bytea WHERE tenant_id = $1", tenant.Value);
        var plant = async () => await PostgresFixture.ExecuteAsync(db.AppConnectionString,
            "INSERT INTO prism_agents.audit_heads (tenant_id, anchor_sequence) VALUES ($1, 4)", AuditFixtures.NewTenant().Value);
        (await move.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
        (await plant.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be("42501");
        (await db.Stores.PostgreSql.Audit.AppendAsync(tenant, AuditFixtures.Draft("next", DateTimeOffset.UtcNow), Ct)).Sequence.Should().Be(6, "appends still move the head");
        (await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, AuditRange.All, Ct)).Intact.Should().BeTrue();
    }

    [Fact]
    public async Task An_inserted_record_is_found_where_the_chain_no_longer_links()
    {
        var tenant = await ChainAsync();
        var second = (await db.Stores.PostgreSql.Audit.ReadAsync(tenant, new AuditRange { FromSequence = 2, ToSequence = 2 }, Ct).ToListAsync(Ct))[0];
        await OwnerAsync("UPDATE prism_agents.audit_records SET sequence = sequence + 1 WHERE tenant_id = $1 AND sequence >= 3", tenant.Value);
        var forged = second with
        {
            Sequence = 3,
            Id = Guid.NewGuid().ToString("D"),
            TargetId = "forged",
            Run = null,
            TraceId = null,
            PrevHash = second.Hash,
            Hash = string.Empty,
        };
        forged = forged with { Hash = AuditHash.Compute(forged) };
        await OwnerAsync("""
            INSERT INTO prism_agents.audit_records (tenant_id, at, sequence, id, actor_kind, actor_id, action, target_kind, target_id, outcome, details, prev_hash, hash)
            VALUES ($1, $2, 3, $3, $4, $5, $6, $7, $8, $9, $10::jsonb, decode($11, 'hex'), decode($12, 'hex'))
            """, tenant.Value, forged.At.UtcDateTime, forged.Id, forged.ActorKind, forged.ActorId, forged.Action, forged.TargetKind, forged.TargetId, forged.Outcome,
            AuditHash.CanonicalDetails(forged.Details), forged.PrevHash, forged.Hash);
        await ExpectBrokenAsync(tenant, 4, "does not link");
    }

    [Fact]
    public async Task A_duplicated_sequence_is_found()
    {
        var tenant = await ChainAsync();
        await OwnerAsync("""
            INSERT INTO prism_agents.audit_records (tenant_id, at, sequence, id, actor_kind, actor_id, action, target_kind, target_id, outcome, run_id, trace_id, details, prev_hash, hash)
            SELECT tenant_id, at + interval '1 second', sequence, id || '-copy', actor_kind, actor_id, action, target_kind, target_id, outcome, run_id, trace_id, details, prev_hash, hash
            FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence = 2
            """, tenant.Value);
        await ExpectBrokenAsync(tenant, 3, "missing or was inserted");
    }

    [Fact]
    public async Task A_reordered_pair_is_found_at_the_first_of_them()
    {
        var tenant = await ChainAsync();
        await OwnerAsync("""
            UPDATE prism_agents.audit_records SET sequence = CASE sequence WHEN 2 THEN 3 ELSE 2 END WHERE tenant_id = $1 AND sequence IN (2, 3)
            """, tenant.Value);
        await ExpectBrokenAsync(tenant, 2, null);
    }

    private async Task<TenantId> ChainAsync()
    {
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(db.Stores.PostgreSql.Audit, tenant, 5);
        (await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, AuditRange.All, Ct)).Intact.Should().BeTrue();
        return tenant;
    }

    private Task OwnerAsync(string sql, params object[] parameters) => PostgresFixture.ExecuteAsync(db.OwnerConnectionString, sql, parameters);

    private async Task ExpectBrokenAsync(TenantId tenant, long sequence, string? reason)
    {
        var result = await db.Stores.PostgreSql.Audit.VerifyAsync(tenant, AuditRange.All, Ct);
        (result.Intact, result.FirstBrokenSequence).Should().Be((false, (long?)sequence));
        if (reason is not null)
        {
            result.Reason.Should().Contain(reason);
        }
    }
}

/// <summary>WP-3.8, <c>AuditExportTests</c> (design 09, section 8.3; SEC-15): through the audit reader over the PostgreSQL stores, an export of a
/// range verifies by itself, it needs <c>audit.export</c>, and the export is itself audited in the tenant's chain.</summary>
[Trait("Category", "Integration")]
public sealed class AuditExportTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_export_of_a_range_verifies_and_is_audited()
    {
        await using var services = AuditFixtures.Services(db.AppConnectionString);
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(services.GetRequiredService<IAuditStore>(), tenant, 5);
        using var export = new MemoryStream();

        await services.GetRequiredService<IAuditReader>().ExportAsync(AuditFixtures.Caller(Permissions.AuditExport), tenant, new AuditRange { FromSequence = 2, ToSequence = 4 }, export, Ct);

        export.Position = 0;
        (await AuditExport.VerifyAsync(export, Ct)).Should().Be(new AuditVerification(true, 3));
        var chain = await services.GetRequiredService<IAuditStore>().ReadAsync(tenant, AuditRange.All, Ct).ToListAsync(Ct);
        (chain[^1].Sequence, chain[^1].Action, chain[^1].TargetId, chain[^1].ActorId).Should().Be((6L, AuditActions.AuditExport, "2..4", "auditor"));
        (await services.GetRequiredService<IAuditStore>().VerifyAsync(tenant, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 6));
    }

    [Fact]
    public async Task An_export_needs_the_permission_and_the_refusal_is_audited()
    {
        await using var services = AuditFixtures.Services(db.AppConnectionString);
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(services.GetRequiredService<IAuditStore>(), tenant, 2);

        var export = async () => await services.GetRequiredService<IAuditReader>().ExportAsync(AuditFixtures.Caller(Permissions.AuditRead), tenant, AuditRange.All, Stream.Null, Ct);

        await export.Should().ThrowAsync<PermissionDeniedException>();
        var last = (await services.GetRequiredService<IAuditStore>().ReadAsync(tenant, AuditRange.All, Ct).ToListAsync(Ct))[^1];
        (last.Action, last.Details["permission"]).Should().Be((AuditActions.AuthorizationRefused, Permissions.AuditExport));
    }

    [Fact]
    public async Task An_export_after_a_purge_starts_at_the_anchor_and_verifies()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(stores.Audit, tenant, 2, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await AuditFixtures.AppendAsync(stores.Audit, tenant, 2, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var purged = await PostgreSqlAuditMaintenance.PurgeAsync(owner, new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), tenant, allowInsecureTransport: true, Ct);
        using var export = new MemoryStream();

        var summary = await AuditExport.WriteAsync(stores.Audit, tenant, AuditRange.All, export, TimeProvider.System, Ct);

        (summary.Records, summary.AnchorSequence).Should().Be((2L, 2L));
        System.Text.Encoding.UTF8.GetString(export.ToArray()).Should().Contain(purged.Tenants[0].AnchorHash, "the export's anchor is the purge's");
        export.Position = 0;
        (await AuditExport.VerifyAsync(export, Ct)).Should().Be(new AuditVerification(true, 2));
    }
}

/// <summary>What the audit tests on PostgreSQL share.</summary>
internal static class AuditFixtures
{
    public static TenantId NewTenant() => new("audit-" + Guid.NewGuid().ToString("N")[..10]);

    public static AuditRecordDraft Draft(string target, DateTimeOffset at) => new()
    {
        ActorKind = AuditActorKinds.Agent,
        ActorId = "support",
        Action = AuditActions.ToolCall,
        TargetKind = "tool",
        TargetId = target,
        Outcome = AuditOutcomes.Succeeded,
        Run = new RunId("run-" + target),
        TraceId = "4bf92f3577b34da6a3ce929d0e0e4736",
        Details = new Dictionary<string, string>
        {
            ["call"] = target,
            ["arguments_sha256"] = new string('a', 64),
            ["note"] = "caf\u00e9 <&>+ \"quoted\" back\\slash\nline \U0001F600",
        },
        At = at,
    };

    public static async Task<List<AuditRecord>> AppendAsync(IAuditStore store, TenantId tenant, int count, DateTimeOffset? from = null)
    {
        var start = from ?? DateTimeOffset.UtcNow;
        var records = new List<AuditRecord>();
        for (var i = 0; i < count; i++)
        {
            records.Add(await store.AppendAsync(tenant, Draft($"call-{i}", start.AddSeconds(i).AddTicks(1234567)), TestContext.Current.CancellationToken));
        }

        return records;
    }

    public static ClaimsPrincipal Caller(params string[] permissions) =>
        new(new ClaimsIdentity([new Claim("sub", "auditor"), .. permissions.Select(p => new Claim("permission", p))], "test"));

    /// <summary>The engine over the PostgreSQL stores, unstarted, with an authorizer that grants what a caller's claims list.</summary>
    public static ServiceProvider Services(string appConnectionString)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero)));
        services.AddSingleton<IPermissionAuthorizer>(new ClaimsAuthorizer());
        services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = appConnectionString;
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = PostgresFixture.ManagementOf(appConnectionString);
        });
        return services.BuildServiceProvider();
    }

    private sealed class ClaimsAuthorizer : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
            ValueTask.FromResult(caller.HasClaim("permission", permission));
    }
}

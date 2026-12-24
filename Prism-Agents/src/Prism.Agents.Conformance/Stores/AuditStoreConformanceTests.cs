using AwesomeAssertions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IAuditStore"/> (design 03, section 6): sequences are gap-free per tenant, two tenants' chains are
/// independent, every record's hash is design 09's rule (<see cref="AuditHash"/>), a read filters by action and run, and verification passes on
/// an untouched chain. The interface offers no update and no delete. The cases of a tampered chain need access past the interface, and are each
/// adapter's own (WP-3.8).</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
[Trait("Category", "Conformance")]
public abstract class AuditStoreConformanceTests<TFixture>(TFixture fixture) : StoreConformanceTests<TFixture>(fixture)
    where TFixture : IStoreFixture
{
    /// <summary>A record is appended to its tenant's chain and read back in order.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_record_is_appended_and_read_back()
    {
        var stores = await StoresAsync();
        var first = await stores.Audit.AppendAsync(Tenants.First, Audit("a") with { Details = new Dictionary<string, string> { ["arguments_sha256"] = "ab" } }, Ct);
        var second = await stores.Audit.AppendAsync(Tenants.First, Audit("b"), Ct);
        (first.Sequence, first.PrevHash, second.Sequence, second.PrevHash).Should().Be((1L, string.Empty, 2L, first.Hash));
        var read = await stores.Audit.ReadAsync(Tenants.First, AuditRange.All, Ct).ToListAsync(Ct);
        read.Should().BeEquivalentTo([first, second], o => o.WithStrictOrdering());
        (await stores.Audit.ReadAsync(Tenants.First, new AuditRange { FromSequence = 2 }, Ct).ToListAsync(Ct)).Should().ContainSingle().Which.TargetId.Should().Be("b");
        (await stores.Audit.ReadAsync(Tenants.Second, AuditRange.All, Ct).ToListAsync(Ct)).Should().BeEmpty("another tenant reads nothing of this chain");
    }

    /// <summary>Sequences are gap-free per tenant under concurrent appends, and two tenants' chains are independent.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Sequences_are_gap_free_per_tenant_and_chains_are_independent()
    {
        var stores = await StoresAsync();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
            await stores.Audit.AppendAsync(i % 2 == 0 ? Tenants.First : Tenants.Second, Audit($"call-{i}"), Ct), Ct)));
        foreach (var tenant in Tenants.Tenants)
        {
            var chain = await stores.Audit.ReadAsync(tenant, AuditRange.All, Ct).ToListAsync(Ct);
            chain.Select(r => r.Sequence).Should().Equal(Enumerable.Range(1, 20).Select(i => (long)i));
            chain.Should().OnlyContain(r => r.Tenant == tenant);
            (await stores.Audit.VerifyAsync(tenant, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 20));
        }
    }

    /// <summary>One tenant's chain stays whole when many records of one run are appended at once, as the calls of one response do when they run
    /// in parallel (WP-1.11): the journal's results (T4) and the records written through the audit store, interleaved. Every record links to the
    /// one before it, the sequences have no gap and no repeat, and verification passes.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task One_tenants_chain_stays_valid_under_many_concurrent_appends_of_one_run()
    {
        const int Calls = 24;
        var stores = await StoresAsync();
        var run = await CreatedAsync(stores, Tenants.First);
        await stores.Journal.RecordResponseAsync(Tenants.First, run.Id, 0, Response(), [.. Enumerable.Range(0, Calls).Select(i => Call($"c{i}", i))], Ct);
        var results = Enumerable.Range(0, Calls).Select(i => (Name: $"c{i}", Result: Result(), Audit: Audit($"c{i}") with { Run = run.Id })).ToList();
        var direct = Enumerable.Range(0, Calls).Select(i => Audit($"direct-{i}") with { Run = run.Id }).ToList();

        await Task.WhenAll(results.Select(r => Task.Run(async () => await stores.Journal.RecordResultAsync(Tenants.First, run.Id, 0, r.Name, r.Result, r.Audit, Ct), Ct))
            .Concat(direct.Select(d => Task.Run(async () => await stores.Audit.AppendAsync(Tenants.First, d, Ct), Ct))));

        var chain = await stores.Audit.ReadAsync(Tenants.First, AuditRange.All, Ct).ToListAsync(Ct);
        chain.Select(r => r.Sequence).Should().Equal(Enumerable.Range(1, 2 * Calls).Select(i => (long)i));
        chain.Select(r => r.TargetId).Should().BeEquivalentTo(results.Select(r => r.Name).Concat(direct.Select(d => d.TargetId)));
        chain[0].PrevHash.Should().BeEmpty();
        chain.Zip(chain.Skip(1)).Should().OnlyContain(pair => pair.Second.PrevHash == pair.First.Hash, "each record links to the one before it");
        chain.Should().OnlyContain(r => r.Hash == AuditHash.Compute(r));
        (await stores.Audit.VerifyAsync(Tenants.First, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 2 * Calls));
    }

    /// <summary>Verification passes on an untouched chain, and on a range of it.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Verification_passes_on_an_untouched_chain()
    {
        var stores = await StoresAsync();
        for (var i = 0; i < 5; i++)
        {
            await stores.Audit.AppendAsync(Tenants.First, Audit($"call-{i}"), Ct);
        }

        (await stores.Audit.VerifyAsync(Tenants.First, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 5));
        (await stores.Audit.VerifyAsync(Tenants.First, new AuditRange { FromSequence = 2, ToSequence = 4 }, Ct)).Should().Be(new AuditVerification(true, 3));
        (await stores.Audit.VerifyAsync(Tenants.Second, AuditRange.All, Ct)).Should().Be(new AuditVerification(true, 0));
    }

    /// <summary>Every record's hash is design 09's rule, over the fields as stored, so that an export of any store verifies with one verifier;
    /// details keep their text, escaped characters included.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_record_hashes_by_the_rule_of_design_09()
    {
        var stores = await StoresAsync();
        var run = RunId.New(TimeProvider.System);
        var details = new Dictionary<string, string> { ["b"] = "caf\u00e9 <&>+ \"quoted\"", ["a"] = "1", ["result_sha256"] = new string('f', 64) };
        var first = await stores.Audit.AppendAsync(Tenants.First, Audit("a") with { Run = run, TraceId = "0af7651916cd43dd8448eb211c80319c", Details = details }, Ct);
        var second = await stores.Audit.AppendAsync(Tenants.First, Audit("b"), Ct);
        foreach (var record in await stores.Audit.ReadAsync(Tenants.First, AuditRange.All, Ct).ToListAsync(Ct))
        {
            record.Hash.Should().Be(AuditHash.Compute(record), "the record {0} is hashed by design 09's rule", record.Sequence);
        }

        first.Hash.Should().Be(AuditHash.Compute(first));
        second.PrevHash.Should().Be(first.Hash);
        var read = (await stores.Audit.ReadAsync(Tenants.First, AuditRange.All, Ct).ToListAsync(Ct))[0];
        (read.Run, read.TraceId).Should().Be((run, "0af7651916cd43dd8448eb211c80319c"));
        read.Details.Should().BeEquivalentTo(details);
    }

    /// <summary>A read filters by action and by run; verification of the same range ignores the filters.</summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task A_read_filters_by_action_and_run()
    {
        var stores = await StoresAsync();
        var run = RunId.New(TimeProvider.System);
        await stores.Audit.AppendAsync(Tenants.First, Audit("a") with { Run = run }, Ct);
        await stores.Audit.AppendAsync(Tenants.First, Audit("b") with { Action = "run.cancel", Run = run }, Ct);
        await stores.Audit.AppendAsync(Tenants.First, Audit("c"), Ct);
        (await stores.Audit.ReadAsync(Tenants.First, new AuditRange { Action = "tool.call" }, Ct).ToListAsync(Ct)).Select(r => r.TargetId).Should().Equal("a", "c");
        (await stores.Audit.ReadAsync(Tenants.First, new AuditRange { Run = run }, Ct).ToListAsync(Ct)).Select(r => r.TargetId).Should().Equal("a", "b");
        (await stores.Audit.ReadAsync(Tenants.First, new AuditRange { Action = "tool.call", Run = run }, Ct).ToListAsync(Ct)).Select(r => r.TargetId).Should().Equal("a");
        (await stores.Audit.VerifyAsync(Tenants.First, new AuditRange { Action = "run.cancel" }, Ct)).Should().Be(new AuditVerification(true, 3));
    }
}

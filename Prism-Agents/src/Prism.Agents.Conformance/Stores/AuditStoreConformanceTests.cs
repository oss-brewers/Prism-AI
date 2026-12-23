using AwesomeAssertions;
using Prism.Agents.Storage;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary><c>TCK-STORE</c> for <see cref="IAuditStore"/> (design 03, section 6): sequences are gap-free per tenant, two tenants' chains are
/// independent, and verification passes on an untouched chain. The interface offers no update and no delete. The cases of a tampered chain need
/// access past the interface, and are each adapter's own (WP-3.8).</summary>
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
}

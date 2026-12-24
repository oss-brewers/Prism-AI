using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Agents.Spikes.Audit;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Spikes.Audit.Tests;

/// <summary>
/// An auditor's verification of an exported audit log, written apart from the platform's own: each record's hash is the
/// SHA-256, in lower-case hex, of the UTF-8 text joining with the unit separator (U+001F) the previous record's hash (empty
/// for the first), the sequence, the time in .NET ticks since 0001-01-01 UTC, the workspace and actor ids, the action, the
/// outcome, the target's kind and id, the client's address (each empty when absent) and the details as JSON with sorted
/// keys. <c>docs/compliance/evidence-pack.md</c> gives the same rule for a verifier in another language.
/// </summary>
// Lifted from Prism-RAG tests/PrismRag.Platform.Tests/ComplianceScenarioTests.cs (AuditChain). What changed is marked "Spike:".
internal static class AuditChain
{
    public static AuditVerification Verify(IReadOnlyList<AuditEventResponse> records)
    {
        var previous = string.Empty;
        long checkedCount = 0;
        foreach (var record in records.OrderBy(record => record.Sequence))
        {
            checkedCount++;
            if (record.Hash != HashOf(previous, record))
            {
                return new AuditVerification(checkedCount, false, record.Sequence);
            }

            previous = record.Hash;
        }

        return new AuditVerification(checkedCount, true, null);
    }

    private static string HashOf(string previous, AuditEventResponse record)
    {
        var details = JsonSerializer.Serialize(new SortedDictionary<string, string>(record.Details.ToDictionary(), StringComparer.Ordinal));
        var text = string.Join(
            '\u001f',
            previous,
            record.Sequence.ToString(CultureInfo.InvariantCulture),
            record.At.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.Tenant?.Value ?? string.Empty, // Spike: record.Workspace?.Value.ToString(), a Guid; now the tenant's id.
            record.Actor?.Value ?? string.Empty, // Spike: record.Actor?.Value.ToString(), a Guid; now the subject.
            record.Action,
            record.Outcome,
            record.TargetKind ?? string.Empty,
            record.TargetId ?? string.Empty,
            record.SourceAddress ?? string.Empty,
            details);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}

/// <summary>
/// Spike: the case of ComplianceScenarioTests that the independent verifier serves ("an intact chain by the platform's verification and by an
/// independent verifier of the export; a broken chain at the right record when one record of a copy is changed"), on the records the lifted
/// writer wrote rather than on the whole API host's scenario, which is Prism-RAG's and left behind.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class IndependentVerifierTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_independent_verifier__agrees_with_the_platforms__and_finds_a_changed_copy_at_that_record()
    {
        await using var platform = await PlatformHarness.CreateAsync(server);
        platform.Time.Advance(TimeSpan.FromTicks(1_234_567));
        await platform.Log.AppendAsync(new AuditRecord("auth.sign_in", AuditRecord.Success, Actor: UserId.Parse("user-1"), SourceAddress: "10.0.0.1"), Cancellation);
        await platform.Log.AppendAsync(new AuditRecord("api_key.create", AuditRecord.Success, TenantId.Parse("tenant-a"), Details: new Dictionary<string, string> { ["status"] = "201", ["note"] = "é <&> +" }), Cancellation);
        await platform.Log.AppendAsync(new AuditRecord("workspace.member_remove", AuditRecord.Success, TenantId.Parse("tenant-a"), UserId.Parse("user-2"), "member", "user-3"), Cancellation);

        var exported = new List<AuditEventResponse>();
        await foreach (var record in platform.Reader.ReadAllAsync(Cancellation))
        {
            exported.Add(record);
        }

        var platformVerdict = await platform.Reader.VerifyAsync(Cancellation);
        var independent = AuditChain.Verify(exported);
        var changed = exported.Select(record => record.Sequence == 2 ? record with { Outcome = AuditRecord.Failure } : record).ToList();

        platformVerdict.Should().Be(new AuditVerification(3, Intact: true, FirstBroken: null));
        independent.Should().Be(platformVerdict);
        AuditChain.Verify(changed).Should().Be(new AuditVerification(2, Intact: false, FirstBroken: 2));
    }
}

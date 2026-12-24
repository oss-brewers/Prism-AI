using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Agents.Spikes.Audit;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Spikes.Audit.Tests;

/// <summary>
/// Spike: the spike's own case, not a parity case. It sets the lifted hash rule beside the rule of design 09, section 8.2 (which WP-3.2
/// implements as the internal AuditChain.Hash of Prism.Agents.Stores.PostgreSql and in SQL in prism_agents.append_audit), written here from
/// the design's text, and shows on one record what the "move with a change" of design 01, section 11 changes in the hashed text.
/// </summary>
[Trait("Category", "Unit")]
public sealed class HashRuleComparisonTests
{
    private const char Separator = '\u001f';

    [Fact]
    public void The_lifted_rule_and_design_09s_rule__hash_different_fields__in_a_different_order()
    {
        var previous = new string('a', 64);
        var at = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero).AddTicks(1_234_560);
        var details = new Dictionary<string, string> { ["status"] = "201", ["note"] = "é <&> +" };
        var record = new AuditRecord("tool.call", AuditRecord.Success, TenantId.Parse("tenant-a"), UserId.Parse("user-1"), "tool", "lookup", "10.0.0.1", details);

        var liftedDetails = AuditTables.DetailsOf(details);
        var lifted = AuditTables.HashOf(previous, 7, at, record, liftedDetails);
        var liftedText = string.Join(Separator, previous, "7", at.UtcTicks.ToString(CultureInfo.InvariantCulture), "tenant-a", "user-1", "tool.call", "success", "tool",
            "lookup", "10.0.0.1", liftedDetails);

        // Design 09, section 8.2: previous hash, tenant, sequence, time as UTC ticks, actor kind, actor id, action, target kind, target id,
        // outcome, run id, trace id, details (JSON, keys in ordinal order; Utf8JsonWriter's default escaping, as WP-3.2's StoreJson.Canonical).
        var designDetails = Canonical(details);
        var designText = string.Join(Separator, previous, "tenant-a", "7", at.UtcTicks.ToString(CultureInfo.InvariantCulture), "user", "user-1", "tool.call", "tool",
            "lookup", "success", "run-1", "0af7651916cd43dd8448eb211c80319c", designDetails);
        var design = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(designText)));

        lifted.Should().Be(Hash(liftedText), "the lifted rule is the text above");
        liftedDetails.Should().Be(designDetails, "both write the details as sorted JSON with .NET's default escaping");
        design.Should().NotBe(lifted);
        // What changes, field by field: the tenant moves before the sequence; the actor gains its kind; the outcome moves after the target;
        // the client's address leaves the hash (and the record); the run id and the trace id join it.
        liftedText.Split(Separator).Should().HaveCount(11);
        designText.Split(Separator).Should().HaveCount(13);
        liftedText.Split(Separator).Except(designText.Split(Separator)).Should().Equal("10.0.0.1");
        designText.Split(Separator).Except(liftedText.Split(Separator)).Should().Equal("user", "run-1", "0af7651916cd43dd8448eb211c80319c");
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Canonical(IReadOnlyDictionary<string, string> details)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in details.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}

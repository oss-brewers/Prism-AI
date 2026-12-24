using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.8, <c>IndependentVerifierTests</c> (design 09, section 8.2, "Published"; SEC-14): <see cref="ExportVerifier"/> was written from
/// the format's document alone (<c>design/Prism-Agents/implementation/records/wp-3.8-audit-export-format.md</c>) and shares no code with the
/// writer: it references neither <c>AuditHash</c> nor <c>AuditExport</c>, and escapes the details by hand. It verifies an export of records
/// written on PostgreSQL, and finds each kind of tampering at the same sequence as the framework's verifier.</summary>
[Trait("Category", "Integration")]
public sealed class IndependentVerifierTests(PostgresFixture db)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_independent_verifier_verifies_an_export_of_records_written_on_PostgreSQL()
    {
        var lines = await ExportAsync(AuditRange.All);
        ExportVerifier.Verify(lines).Should().Be((true, (long?)null), "an untouched export verifies");
        var range = await ExportAsync(new AuditRange { FromSequence = 3, ToSequence = 5 });
        ExportVerifier.Verify(range).Should().Be((true, (long?)null), "an export of a range verifies by its anchor");
    }

    [Fact]
    public void The_independent_canonical_form_is_the_documents_example()
    {
        ExportVerifier.Canonical(new Dictionary<string, string> { ["b"] = "café <&>", ["a"] = "1" }).Should().Be("""{"a":"1","b":"caf\u00E9 \u003C\u0026\u003E"}""");
        ExportVerifier.Canonical(new Dictionary<string, string>()).Should().Be("{}");
        ExportVerifier.Canonical(new Dictionary<string, string> { ["B"] = "\"'+`/\\\n\r\t\b\f\u0001\u007f😀" }).Should()
            .Be("""{"B":"\u0022\u0027\u002B\u0060/\\\n\r\t\b\f\u0001\u007F\uD83D\uDE00"}""");
    }

    [Theory]
    [InlineData("field", 3L)]
    [InlineData("detail", 3L)]
    [InlineData("deleted", 3L)]
    [InlineData("inserted", 3L)]
    [InlineData("reordered", 2L)]
    [InlineData("anchor", 1L)]
    [InlineData("cut", 7L)]
    [InlineData("exported_at", null)]
    public async Task The_independent_verifier_finds_each_tampering_where_the_framework_does(string tampering, long? sequence)
    {
        var lines = await ExportAsync(AuditRange.All);
        switch (tampering)
        {
            case "field":
                lines[3] = Change(lines[3], r => r["actor_id"] = "mallory");
                break;
            case "detail":
                lines[3] = Change(lines[3], r => r["details"]!["call"] = "forged");
                break;
            case "deleted":
                lines.RemoveAt(3);
                break;
            case "inserted":
                lines.Insert(3, lines[2]);
                break;
            case "reordered":
                (lines[2], lines[3]) = (lines[3], lines[2]);
                break;
            case "anchor":
                lines[0] = Change(lines[0], a => a["anchor_hash"] = new string('0', 64));
                break;
            case "cut":
                lines.RemoveAt(lines.Count - 1);
                break;
            default:
                lines[0] = Change(lines[0], a => a["exported_at"] = "2000-01-01T00:00:00Z");
                break;
        }

        var independent = ExportVerifier.Verify(lines);
        independent.Intact.Should().BeFalse();
        independent.FirstBroken.Should().Be(sequence);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => l + "\n"))));
        var framework = await AuditExport.VerifyAsync(stream, Ct);
        (framework.Intact, framework.FirstBrokenSequence).Should().Be((false, sequence), "the two verifiers agree");
    }

    private async Task<List<string>> ExportAsync(AuditRange range)
    {
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(db.Stores.PostgreSql.Audit, tenant, 6);
        using var stream = new MemoryStream();
        await AuditExport.WriteAsync(db.Stores.PostgreSql.Audit, tenant, range, stream, TimeProvider.System, Ct);
        return [.. Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)];
    }

    private static string Change(string line, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(line)!.AsObject();
        change(node);
        return node.ToJsonString();
    }

    /// <summary>The verifier of the document's section 4, from its sections 2 and 3 alone.</summary>
    private static class ExportVerifier
    {
        public static (bool Intact, long? FirstBroken) Verify(IReadOnlyList<string> lines)
        {
            var anchor = JsonElement.Parse(lines[0]);
            if (anchor.GetProperty("kind").GetString() != "anchor" || anchor.GetProperty("format").GetString() != "prism-agents-audit"
                || anchor.GetProperty("version").GetInt32() != 1)
            {
                return (false, null);
            }

            var tenant = anchor.GetProperty("tenant").GetString()!;
            var expected = anchor.GetProperty("anchor_sequence").GetInt64() + 1;
            var previous = anchor.GetProperty("anchor_hash").GetString()!;
            var before = new StringBuilder(lines[0]).Append('\n');
            for (var i = 1; i < lines.Count; i++)
            {
                var line = JsonElement.Parse(lines[i]);
                if (line.GetProperty("kind").GetString() == "end")
                {
                    var intact = i == lines.Count - 1
                        && line.GetProperty("records").GetInt64() == i - 1
                        && line.GetProperty("last_sequence").GetInt64() == expected - 1
                        && line.GetProperty("last_hash").GetString() == previous
                        && line.GetProperty("digest").GetString() == Hex(SHA256.HashData(Encoding.UTF8.GetBytes(before.ToString())));
                    return (intact, intact || line.GetProperty("records").GetInt64() == i - 1 ? null : (long?)expected);
                }

                var sequence = line.GetProperty("sequence").GetInt64();
                if (sequence != expected || line.GetProperty("tenant").GetString() != tenant || line.GetProperty("prev_hash").GetString() != previous)
                {
                    return (false, expected);
                }

                var ticks = line.GetProperty("at_ticks").GetInt64();
                var details = line.GetProperty("details").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
                string[] fields =
                [
                    previous, tenant, sequence.ToString(CultureInfo.InvariantCulture), ticks.ToString(CultureInfo.InvariantCulture),
                    S(line, "actor_kind"), S(line, "actor_id"), S(line, "action"), S(line, "target_kind"), S(line, "target_id"), S(line, "outcome"),
                    S(line, "run_id"), S(line, "trace_id"), Canonical(details),
                ];
                var hash = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', fields))));
                if (hash != line.GetProperty("hash").GetString()
                    || DateTimeOffset.Parse(S(line, "at"), CultureInfo.InvariantCulture).UtcTicks != ticks)
                {
                    return (false, sequence);
                }

                previous = hash;
                expected++;
                before.Append(lines[i]).Append('\n');
            }

            return (false, expected);
        }

        // Section 2.1: members in ordinal order of their keys, no space, the escapes listed.
        public static string Canonical(IReadOnlyDictionary<string, string> details)
        {
            var text = new StringBuilder("{");
            foreach (var key in details.Keys.Order(StringComparer.Ordinal))
            {
                if (text.Length > 1)
                {
                    text.Append(',');
                }

                text.Append('"').Append(Escape(key)).Append("\":\"").Append(Escape(details[key])).Append('"');
            }

            return text.Append('}').ToString();
        }

        private static string Escape(string value)
        {
            var text = new StringBuilder();
            foreach (var c in value)
            {
                text.Append(c switch
                {
                    '\\' => @"\\",
                    '\n' => @"\n",
                    '\r' => @"\r",
                    '\t' => @"\t",
                    '\b' => @"\b",
                    '\f' => @"\f",
                    _ when c < ' ' || c > '~' || "\"&'+<>`".Contains(c, StringComparison.Ordinal) => "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture),
                    _ => c.ToString(),
                });
            }

            return text.ToString();
        }

        private static string S(JsonElement line, string name) =>
            line.GetProperty(name).ValueKind == JsonValueKind.Null ? string.Empty : line.GetProperty(name).GetString()!;

        private static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }
}

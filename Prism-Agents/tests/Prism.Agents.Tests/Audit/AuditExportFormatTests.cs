using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Audit;

/// <summary>WP-3.8: the export's format and its verification, on the in-memory store (design 09, section 8.3): the anchor line, a line per
/// record with every field of section 8.2, the end line that counts and seals; each kind of tampering with a file is found, and named.</summary>
[Trait("Category", "Component")]
public sealed class AuditExportFormatTests
{
    private static readonly TenantId Acme = new("acme");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_export_has_an_anchor_a_line_per_record_and_an_end()
    {
        var lines = await ExportAsync(5, new AuditRange { FromSequence = 2 });

        lines.Should().HaveCount(6);
        var anchor = JsonNode.Parse(lines[0])!;
        ((string?)anchor["kind"], (string?)anchor["format"], (int?)anchor["version"], (string?)anchor["tenant"], (long?)anchor["anchor_sequence"]).Should()
            .Be(("anchor", AuditExport.Format, AuditExport.Version, "acme", 1L));
        var first = JsonNode.Parse(lines[1])!;
        ((string?)anchor["anchor_hash"]).Should().Be((string?)first["prev_hash"]);
        first.AsObject().Select(p => p.Key).Should().Equal("kind", "tenant", "sequence", "id", "at", "at_ticks", "actor_kind", "actor_id", "action", "target_kind",
            "target_id", "outcome", "run_id", "trace_id", "details", "prev_hash", "hash");
        var end = JsonNode.Parse(lines[^1])!;
        ((string?)end["kind"], (long?)end["records"], (long?)end["last_sequence"]).Should().Be(("end", 4L, 5L));
    }

    [Fact]
    public async Task An_export_of_an_empty_range_verifies()
    {
        var lines = await ExportAsync(2, new AuditRange { FromSequence = 9 });
        (await VerifyAsync(lines)).Should().Be(new AuditVerification(true, 0));
    }

    [Fact]
    public async Task An_untouched_export_verifies()
    {
        (await VerifyAsync(await ExportAsync(5, AuditRange.All))).Should().Be(new AuditVerification(true, 5));
        (await VerifyAsync(await ExportAsync(5, new AuditRange { FromSequence = 3, ToSequence = 4 }))).Should().Be(new AuditVerification(true, 2));
    }

    [Fact]
    public async Task A_changed_field_is_found_at_its_record()
    {
        var lines = await ExportAsync(5, AuditRange.All);
        lines[3] = Change(lines[3], r => r["outcome"] = "failed");
        var result = await VerifyAsync(lines);
        (result.Intact, result.FirstBrokenSequence).Should().Be((false, 3L));
        result.Reason.Should().Contain("changed");
    }

    [Fact]
    public async Task A_changed_detail_or_time_is_found_at_its_record()
    {
        var lines = await ExportAsync(5, AuditRange.All);
        var detail = lines.ToList();
        detail[2] = Change(detail[2], r => r["details"]!["call"] = "other");
        (await VerifyAsync(detail)).FirstBrokenSequence.Should().Be(2);
        var time = lines.ToList();
        time[4] = Change(time[4], r => r["at"] = "2020-01-01T00:00:00.0000000+00:00");
        (await VerifyAsync(time)).FirstBrokenSequence.Should().Be(4);
    }

    [Fact]
    public async Task A_deleted_an_inserted_and_a_reordered_record_are_each_found()
    {
        var lines = await ExportAsync(5, AuditRange.All);
        var deleted = lines.ToList();
        deleted.RemoveAt(3);
        (await VerifyAsync(deleted)).FirstBrokenSequence.Should().Be(3, "the record 3 is missing");
        var inserted = lines.ToList();
        inserted.Insert(3, lines[2]);
        (await VerifyAsync(inserted)).FirstBrokenSequence.Should().Be(3, "a copy of the record 2 stands where 3 should");
        var reordered = lines.ToList();
        (reordered[2], reordered[3]) = (reordered[3], reordered[2]);
        (await VerifyAsync(reordered)).FirstBrokenSequence.Should().Be(2, "the record 3 stands where 2 should");
    }

    [Fact]
    public async Task A_cut_export_a_changed_anchor_and_a_changed_end_are_found()
    {
        var lines = await ExportAsync(5, AuditRange.All);
        var cut = lines.Take(4).ToList();
        (await VerifyAsync(cut)).Reason.Should().Contain("no end line");
        var lastCut = lines.Take(5).Append(lines[^1]).ToList();
        var shorter = await VerifyAsync(lastCut);
        (shorter.Intact, shorter.FirstBrokenSequence).Should().Be((false, 5L), "the end line counts five records and four are left");
        var anchor = lines.ToList();
        anchor[0] = Change(anchor[0], a => a["anchor_hash"] = new string('0', 64));
        (await VerifyAsync(anchor)).FirstBrokenSequence.Should().Be(1);
        var sealedLine = lines.ToList();
        sealedLine[0] = Change(sealedLine[0], a => a["exported_at"] = "1999-01-01T00:00:00Z");
        var digest = await VerifyAsync(sealedLine);
        (digest.Intact, digest.FirstBrokenSequence).Should().Be((false, null));
        digest.Reason.Should().Contain("digest");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"kind":"anchor","format":"something-else","version":1}""")]
    [InlineData("""{"kind":"anchor","format":"prism-agents-audit","version":1}""")]
    public async Task A_file_that_is_not_an_export_does_not_verify(string first)
    {
        var result = await VerifyAsync([first]);
        (result.Intact, result.Checked).Should().Be((false, 0L));
    }

    [Fact]
    public async Task A_line_that_is_neither_a_record_nor_the_end_or_follows_the_end_is_found()
    {
        var lines = await ExportAsync(2, AuditRange.All);
        (await VerifyAsync([lines[0], """{"kind":"note"}""", .. lines[1..]])).Intact.Should().BeFalse();
        (await VerifyAsync([lines[0], "{", .. lines[1..]])).Intact.Should().BeFalse();
        (await VerifyAsync([.. lines, lines[^1]])).Reason.Should().Contain("follows the end");
        (await VerifyAsync([lines[0], Change(lines[1], r => r.Remove("sequence")), .. lines[2..]])).Reason.Should().Contain("incomplete");
        (await VerifyAsync([lines[0], Change(lines[1], r => r["tenant"] = "globex"), .. lines[2..]])).Reason.Should().Contain("another tenant");
    }

    private static async Task<List<string>> ExportAsync(int records, AuditRange range)
    {
        var store = new InMemoryStores(TimeProvider.System).Audit;
        for (var i = 1; i <= records; i++)
        {
            await store.AppendAsync(Acme, new AuditRecordDraft
            {
                ActorKind = AuditActorKinds.Agent,
                ActorId = "support",
                Action = AuditActions.ToolCall,
                TargetKind = "tool",
                TargetId = $"tool-{i}",
                Outcome = AuditOutcomes.Succeeded,
                Details = new Dictionary<string, string> { ["call"] = $"c{i}", ["note"] = "caf\u00e9 <&>" },
                At = new DateTimeOffset(2026, 12, 24, 10, 0, i, TimeSpan.Zero).AddTicks(1234567),
            }, Ct);
        }

        using var stream = new MemoryStream();
        await AuditExport.WriteAsync(store, Acme, range, stream, TimeProvider.System, Ct);
        return [.. Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)];
    }

    private static async Task<AuditVerification> VerifyAsync(IEnumerable<string> lines)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => l + "\n"))));
        return await AuditExport.VerifyAsync(stream, Ct);
    }

    private static string Change(string line, Action<JsonObject> change)
    {
        var node = JsonNode.Parse(line)!.AsObject();
        change(node);
        return node.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default });
    }
}

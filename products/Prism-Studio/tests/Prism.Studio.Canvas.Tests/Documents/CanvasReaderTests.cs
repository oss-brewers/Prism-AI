using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Tests.Documents;

/// <summary>The reader never throws (T5.1): each malformed input is answered with its code, its place and a reason.</summary>
public sealed class CanvasReaderTests
{
    public static TheoryData<string, string, string> Malformed => new()
    {
        { "not json", "CNV-101", "" },
        { "", "CNV-101", "" },
        { "[1]", "CNV-101", "" },
        { "42", "CNV-101", "" },
        { "null", "CNV-101", "" },
        { """{"kind":"flow","nodes":[],"edges":[]}""", "CNV-102", "/schemaVersion" },
        { """{"schemaVersion":2,"kind":"flow","nodes":[],"edges":[]}""", "CNV-102", "/schemaVersion" },
        { """{"schemaVersion":"1.0","kind":"robot","nodes":[{"id":"a"}],"edges":[]}""", "CNV-101", "/kind" },
        { """{"schemaVersion":"1.1","kind":"agent","nodes":[],"edges":[]}""", "CNV-102", "/schemaVersion" },
        { """{"schemaVersion":"3.0","kind":"flow","nodes":[],"edges":[]}""", "CNV-102", "/schemaVersion" },
        { """{"schemaVersion":"2.0","kind":"robot","nodes":[],"edges":[]}""", "CNV-101", "/kind" },
        { """{"schemaVersion":"2.0","kind":"Flow","nodes":[],"edges":[]}""", "CNV-101", "/kind" },
        { """{"schemaVersion":"2.0","kind":2,"nodes":[],"edges":[]}""", "CNV-101", "/kind" },
        { """{"schemaVersion":"2.0","nodes":[],"edges":[]}""", "CNV-101", "/kind" },
        { """{"schemaVersion":"2.0","kind":"flow","edges":[]}""", "CNV-101", "/nodes" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[]}""", "CNV-101", "/edges" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":{},"edges":[]}""", "CNV-101", "/nodes" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"type":"begin"}],"edges":[]}""", "CNV-101", "/nodes/0/id" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a"}],"edges":[]}""", "CNV-101", "/nodes/0/type" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":7,"type":"begin"}],"edges":[]}""", "CNV-101", "/nodes/0/id" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"","type":"begin"}],"edges":[]}""", "CNV-101", "/nodes/0/id" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin","config":[]}],"edges":[]}""", "CNV-101", "/nodes/0/config" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"begin","name":3}],"edges":[]}""", "CNV-101", "/nodes/0/name" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"loop","body":{"nodes":[{"id":"b"}],"edges":[]}}],"edges":[]}""", "CNV-101", "/nodes/0/body/nodes/0/type" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"a","type":"loop","body":{"nodes":[]}}],"edges":[]}""", "CNV-101", "/nodes/0/body/edges" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[{"from":"a"}]}""", "CNV-101", "/edges/0/to" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[{"from":"a","to":"b","port":""}]}""", "CNV-101", "/edges/0/port" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"settings":[]}""", "CNV-101", "/settings" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"variables":{"conversation":[{"type":"string"}]}}""", "CNV-101", "/variables/conversation/0/key" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"variables":{"conversation":[{"key":"k","type":"date"}]}}""", "CNV-101", "/variables/conversation/0/type" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"variables":{"environment":[{"key":"k","secret":"yes"}]}}""", "CNV-101", "/variables/environment/0/secret" },
        { """{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"layout":"left"}""", "CNV-101", "/layout" },
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void A_malformed_input_is_answered_with_a_reason(string json, string code, string pointer)
    {
        var reading = CanvasReader.Read(json);

        reading.IsReadable.Should().BeFalse();
        reading.Document.Should().BeNull();
        reading.Problem!.Code.Should().Be(code);
        reading.Problem.Pointer.Should().Be(pointer);
        reading.Problem.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void No_input_at_all_is_a_reason_too()
    {
        CanvasReader.Read((string?)null).Problem!.Code.Should().Be("CNV-101");
        CanvasReader.Read((JsonNode?)null).Problem!.Code.Should().Be("CNV-101");
    }

    [Fact]
    public void Nesting_past_any_document_is_refused_not_overflowed()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 5000)) + string.Concat(Enumerable.Repeat("]", 5000));

        CanvasReader.Read($$"""{"schemaVersion":"2.0","kind":"flow","nodes":[],"edges":[],"x":{{deep}}}""").Problem!.Code.Should().Be("CNV-101");
    }

    [Fact]
    public void Every_fault_is_listed_and_the_first_is_the_problem()
    {
        var reading = CanvasReader.Read("""{"schemaVersion":"2.0","kind":"robot","nodes":[{"id":1}],"edges":[]}""");

        reading.Faults.Select(f => f.Pointer).Should().Equal("/kind", "/nodes/0/type", "/nodes/0/id");
        reading.Problem!.Pointer.Should().Be(reading.Faults[0].Pointer);
        reading.Json.Should().NotBeNull("the JSON as sent is kept, for the validator to report on");
    }

    [Fact]
    public void A_readable_document_keeps_the_json_it_was_read_from_unchanged()
    {
        var json = JsonNode.Parse(CanvasDocumentTests.Full)!;
        var before = json.ToJsonString();

        var reading = CanvasReader.Read(json);

        reading.IsReadable.Should().BeTrue();
        ((object?)reading.Json).Should().BeSameAs(json);
        json.ToJsonString().Should().Be(before);
        reading.Faults.Should().BeEmpty();
    }

    [Fact]
    public void What_breaks_a_rule_but_not_the_schema_is_read_for_the_validator_to_report()
    {
        // A reserved id, a duplicate id, a bad key and a secret with a value are CNV-103, -105 and -106: findings, not unreadable.
        var reading = CanvasReader.Read("""
            {"schemaVersion":"2.0","kind":"flow","nodes":[{"id":"sys","type":"begin"},{"id":"sys","type":"begin"}],"edges":[],
             "variables":{"conversation":[{"key":"1bad"}],"environment":[{"key":"k","secret":true,"value":"oops"}]},"settings":{"unknown":true}}
            """);

        reading.IsReadable.Should().BeTrue();
        reading.Document!.Nodes.Should().HaveCount(2);
    }

    [Fact]
    public void The_reader_reads_schema_two_and_upgrades_one()
    {
        CanvasReader.Versions.Should().Equal("1.0", "2.0");
        JsonSerializer.Serialize(CanvasKind.Context).Should().Be("\"context\"");
    }
}

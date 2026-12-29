using System.Text;
using System.Text.Json;
using Prism.Studio.Operate.Evaluation;
using Component = Prism.Agents.Evaluation;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.5: the component's own example sets import into Studio's form and export unchanged: what Studio writes, the component's reader reads
/// as it read the original, case for case and expectation for expectation; JSON Lines written as Studio writes them come back as the same text; and
/// Studio refuses what the component refuses.</summary>
[Trait("Category", "Unit")]
public sealed class EvaluationSetTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "evaluation", name), Encoding.UTF8);

    public static TheoryData<string> Sets => new() { "support-orders.json", "guide-support-orders.json", "refunds.json", "orders.jsonl" };

    [Theory]
    [MemberData(nameof(Sets))]
    public void The_components_example_sets_import_and_export_unchanged(string file)
    {
        var text = Fixture(file);
        var original = Component.EvaluationSet.Parse(Path.GetFileNameWithoutExtension(file), text);

        var imported = EvaluationForms.Parse(Path.GetFileNameWithoutExtension(file), text);
        imported.Cases.Select(c => c.Key).Should().Equal(original.Cases.Select(c => c.Id));

        // As JSON Lines, the cases come back as they were; as one set object, so do its name, its agent and its graders.
        var lines = EvaluationForms.WriteJsonLines(imported.Cases);
        // The component knows a file of one line as JSON Lines by its name, as it reads a .jsonl file.
        var fromLines = Component.EvaluationSet.Parse(original.Name + ".jsonl", lines);
        Describe(fromLines.Cases).Should().Be(Describe(original.Cases));

        var json = EvaluationForms.WriteJson(imported);
        var fromJson = Component.EvaluationSet.Parse("ignored", json);
        (fromJson.Name, fromJson.Agent).Should().Be((original.Name, original.Agent));
        fromJson.Graders.Should().Equal(original.Graders);
        Describe(fromJson.Cases).Should().Be(Describe(original.Cases));

        // And what Studio wrote, Studio reads back to the same form, so that an export imported again changes nothing.
        EvaluationForms.WriteJsonLines(EvaluationForms.Parse("again", lines).Cases).Should().Be(lines);
    }

    [Fact]
    public void Json_lines_written_as_studio_writes_them_come_back_as_the_same_text()
    {
        var text = Fixture("orders.jsonl").Replace("\r\n", "\n", StringComparison.Ordinal);
        EvaluationForms.WriteJsonLines(EvaluationForms.Parse("orders", text).Cases).Should().Be(text);
    }

    [Fact]
    public void Every_expectation_is_read_as_the_component_reads_it()
    {
        var set = EvaluationForms.Parse("fallback", Fixture("refunds.json"));
        (set.Name, set.Agent).Should().Be(("refunds", "support"));
        set.Graders.Should().Equal("relevance", "Coherence");
        var c = set.Cases.Should().ContainSingle().Subject;
        c.History.Select(t => (t.Role, t.Text)).Should().Equal(("user", "I bought order 42."), ("assistant", "Noted."), ("system", "Be brief."));
        var e = Expectations.Read(c.Expect);
        (e.Status, e.EndReason).Should().Be(("Completed", "StepLimit"));
        e.ToolsCalled.Should().Equal("refund_order");
        e.ToolsNotCalled.Should().Equal("delete_order");
        e.ToolOrder.Should().Equal("find_order", "refund_order");
        (e.OutputEquals, e.OutputMatches).Should().Be(("Done.", "\\d+"));
        e.OutputContains.Should().Equal("refund");
        e.OutputSchema!.Value.GetProperty("type").GetString().Should().Be("object");
        (e.CitationsRequired, e.MaxCost, e.MaxSteps, e.MaxTokens).Should().Be((true, 0.5m, 4, 2000L));
        e.CitedSources.Should().Equal("https://example.com");
    }

    public static TheoryData<string, string> Refused => new()
    {
        { """{"cases": [{"id": "a", "input": "Hi.", "expect": {"outptu": {"contains": ["x"]}}}]}""", "outptu" },
        { """{"cases": [{"input": "Hi."}]}""", "'id'" },
        { """{"cases": [{"id": "a"}]}""", "'input'" },
        { """{"cases": [{"id": "a", "input": "One."}, {"id": "a", "input": "Two."}]}""", "two cases" },
        { """{"cases": [{"id": "a", "input": "Hi.", "expect": {"status": "finished"}}]}""", "status" },
        { """{"cases": [{"id": "a", "input": "Hi.", "expect": {"output": {"matches": "("}}}]}""", "regular expression" },
        { """{"cases": [{"id": "a", "input": "Hi.", "expect": {"maxSteps": -1}}]}""", "maxSteps" },
        { """{"graders": ["taste"], "cases": []}""", "taste" },
        { """{"cases": [{"id": "a", "input": "Hi.", "history": [{"role": "robot", "text": "x"}]}]}""", "role" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void Studio_refuses_what_the_component_refuses(string text, string named)
    {
        var component = () => Component.EvaluationSet.Parse("set", text);
        component.Should().Throw<InvalidDataException>();
        var studio = () => EvaluationForms.Parse("set", text);
        studio.Should().Throw<InvalidDataException>().Which.Message.Should().Contain(named);
    }

    [Fact]
    public void A_case_alone_and_an_expectation_are_checked_as_the_form_says()
    {
        var item = EvaluationForms.ParseCase(JsonElement.Parse("""{"id": "c1", "input": "Hello.", "expect": {"endReason": "time-limit"}}"""));
        Expectations.Read(item.Expect).EndReason.Should().Be("TimeLimit");
        var wrong = () => EvaluationForms.CheckExpect(JsonElement.Parse("""{"tools": {"caled": []}}"""));
        wrong.Should().Throw<InvalidDataException>().Which.Message.Should().Contain("caled");
    }

    // The cases as the component read them, in words: every field of every case and of its expectations.
    private static string Describe(IEnumerable<Component.EvaluationCase> cases)
    {
        var text = new StringBuilder();
        foreach (var c in cases)
        {
            var e = c.Expect;
            text.AppendLine($"{c.Id}|{c.Input}|{string.Join(";", c.History.Select(m => $"{m.Role}:{m.Text}"))}|{string.Join(",", c.Tags)}");
            text.AppendLine($"  {e.Status}|{e.EndReason}|{string.Join(",", e.ToolsCalled)}|{string.Join(",", e.ToolsNotCalled)}|{(e.ToolOrder is null ? "-" : string.Join(",", e.ToolOrder))}");
            text.AppendLine($"  {e.OutputEquals}|{string.Join(",", e.OutputContains)}|{e.OutputMatches}|{(e.OutputSchema is { } schema ? JsonSerializer.Serialize(schema) : null)}");
            text.AppendLine($"  {e.CitationsRequired}|{string.Join(",", e.CitedSources)}|{e.MaxCost}|{e.MaxSteps}|{e.MaxTokens}");
        }

        return text.ToString();
    }
}

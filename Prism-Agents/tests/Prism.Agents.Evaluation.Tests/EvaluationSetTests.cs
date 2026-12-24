using Microsoft.Extensions.AI;
using Prism.Agents.Runs;

namespace Prism.Agents.Evaluation.Tests;

/// <summary>WP-8.7: an evaluation set as files (design 13, section 7): a set document, an array of cases, one case on each line, a folder of files;
/// every expectation read; a misspelt key, a missing identifier and a duplicate refused with the file, the case and the key.</summary>
[Trait("Category", "Unit")]
public sealed class EvaluationSetTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_set_document_reads_every_expectation()
    {
        var set = EvaluationSet.Parse("fallback", """
            {
              // A comment and a trailing comma are allowed.
              "name": "refunds", "agent": "support", "graders": ["relevance", "Coherence"],
              "cases": [{
                "id": "refund-1", "input": "Refund order 42.", "tags": ["refunds", "money"],
                "history": [{"role": "user", "text": "I bought order 42."}, {"role": "assistant", "text": "Noted."}, {"role": "system", "text": "Be brief."}],
                "expect": {
                  "status": "completed", "endReason": "step_limit",
                  "tools": {"called": ["refund_order"], "notCalled": ["delete_order"], "order": ["find_order", "refund_order"]},
                  "output": {"equals": "Done.", "contains": ["refund"], "matches": "\\d+", "schema": {"type": "object"}},
                  "citations": {"required": true, "sources": ["https://example.com"]},
                  "maxCost": 0.5, "maxSteps": 4, "maxTokens": 2000,
                },
              }],
            }
            """);

        (set.Name, set.Agent).Should().Be(("refunds", "support"));
        set.Graders.Should().Equal("relevance", "Coherence");
        var c = set.Cases.Should().ContainSingle().Subject;
        (c.Id, c.Input).Should().Be(("refund-1", "Refund order 42."));
        c.Tags.Should().Equal("refunds", "money");
        c.History.Select(m => (m.Role, m.Text)).Should().Equal((ChatRole.User, "I bought order 42."), (ChatRole.Assistant, "Noted."), (ChatRole.System, "Be brief."));
        var e = c.Expect;
        (e.Status, e.EndReason).Should().Be((RunStatus.Completed, RunEndReason.StepLimit));
        e.ToolsCalled.Should().Equal("refund_order");
        e.ToolsNotCalled.Should().Equal("delete_order");
        e.ToolOrder.Should().Equal("find_order", "refund_order");
        (e.OutputEquals, e.OutputMatches).Should().Be(("Done.", "\\d+"));
        e.OutputContains.Should().Equal("refund");
        e.OutputSchema!.Value.GetProperty("type").GetString().Should().Be("object");
        (e.CitationsRequired, e.MaxCost, e.MaxSteps, e.MaxTokens).Should().Be((true, 0.5m, 4, 2000L));
        e.CitedSources.Should().Equal("https://example.com");
        set.WithTags("money").Cases.Should().HaveCount(1);
        set.WithTags("other").Cases.Should().BeEmpty();
        set.WithTags().Should().BeSameAs(set);
    }

    [Fact]
    public async Task A_set_reads_from_an_array_a_jsonl_file_and_a_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"prism-agents-set-{Guid.NewGuid():N}", "orders");
        Directory.CreateDirectory(folder);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "a.json"), """{"agent": "support", "cases": [{"id": "a1", "input": "One."}]}""", Ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "b.jsonl"), "{\"id\": \"b1\", \"input\": \"Two.\"}\n\n{\"id\": \"b2\", \"input\": \"Three.\"}\n", Ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "notes.txt"), "not a set", Ct);
            var array = Path.Combine(folder, "..", "array.json");
            await File.WriteAllTextAsync(array, """[{"id": "x", "input": "Hi."}, {"id": "y", "input": "Bye."}]""", Ct);

            var fromFolder = await EvaluationSet.LoadAsync(folder, Ct);
            var fromArray = await EvaluationSet.LoadAsync(array, Ct);
            var fromLines = await EvaluationSet.LoadAsync(Path.Combine(folder, "b.jsonl"), Ct);
            var unnamedLines = EvaluationSet.Parse("lines", "{\"id\": \"l1\", \"input\": \"One.\"}\n{\"id\": \"l2\", \"input\": \"Two.\"}");

            (fromFolder.Name, fromFolder.Agent).Should().Be(("orders", "support"));
            fromFolder.Cases.Select(c => c.Id).Should().Equal("a1", "b1", "b2");
            (fromArray.Name, fromArray.Agent).Should().Be(("array", null));
            fromArray.Cases.Select(c => c.Id).Should().Equal("x", "y");
            fromLines.Name.Should().Be("b");
            unnamedLines.Cases.Select(c => c.Id).Should().Equal("l1", "l2");
            fromArray.Cases[0].Expect.Should().Be(new EvaluationExpectations());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"tool": {}}}]}""", "'tool' is not a key here")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"output": {"contain": ["x"]}}}]}""", "'contain' is not a key here")]
    [InlineData("""{"cases": [{"input": "x"}]}""", "case 1: a case has an 'id'")]
    [InlineData("""{"cases": [{"id": "a"}]}""", "case 1 ('a'): a case has an 'input'")]
    [InlineData("""{"cases": [{"id": "a", "input": "x"}, {"id": "a", "input": "y"}]}""", "two cases with the identifier 'a'")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"status": "finished"}}]}""", "'status' is one of")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"endReason": "3"}}]}""", "'endReason' is one of")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"maxSteps": -1}}]}""", "'maxSteps' is a number of at least zero")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"output": {"matches": "("}}}]}""", "'matches' is not a valid regular expression")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"output": {"schema": "object"}}}]}""", "'schema' is a JSON schema")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "expect": {"citations": {"required": "yes"}}}]}""", "'required' is true or false")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "tags": "one"}]}""", "'tags' is an array of strings")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "history": [{"role": "tool", "text": "t"}]}]}""", "the role 'user', 'assistant' or 'system'")]
    [InlineData("""{"cases": [{"id": "a", "input": "x", "history": {}}]}""", "'history' is an array of messages")]
    [InlineData("""{"cases": [{"id": 1, "input": "x"}]}""", "'id' is a string")]
    [InlineData("""{"graders": ["taste"], "cases": []}""", "the grader 'taste'")]
    [InlineData("""{"name": "n"}""", "a set has 'cases'")]
    [InlineData("""{"cases": [1]}""", "a case is a JSON object")]
    [InlineData("42", "an evaluation set is a JSON object")]
    [InlineData("{not json", "not valid JSON")]
    public void A_malformed_set_is_refused_with_the_case_and_the_key(string json, string message)
    {
        var parse = () => EvaluationSet.Parse("cases.json", json);

        parse.Should().Throw<InvalidDataException>().Which.Message.Should().Contain(message).And.StartWith("cases.json");
    }

    [Fact]
    public async Task A_missing_file_an_empty_folder_and_folders_that_disagree_are_refused()
    {
        var root = Path.Combine(Path.GetTempPath(), $"prism-agents-set-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var missing = () => EvaluationSet.LoadAsync(Path.Combine(root, "none.json"), Ct);
            var empty = () => EvaluationSet.LoadAsync(root, Ct);
            await missing.Should().ThrowAsync<FileNotFoundException>();
            (await empty.Should().ThrowAsync<InvalidDataException>()).Which.Message.Should().Contain("holds no .json or .jsonl file");

            await File.WriteAllTextAsync(Path.Combine(root, "a.json"), """{"agent": "one", "cases": [{"id": "a", "input": "x"}]}""", Ct);
            await File.WriteAllTextAsync(Path.Combine(root, "b.json"), """{"agent": "two", "cases": [{"id": "b", "input": "y"}]}""", Ct);
            var disagree = () => EvaluationSet.LoadAsync(root, Ct);
            (await disagree.Should().ThrowAsync<InvalidDataException>()).Which.Message.Should().Contain("name different agents: one, two");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void The_graders_are_the_library_s_quality_evaluators()
    {
        QualityGraders.Names.Should().Equal("coherence", "fluency", "relevance");
        QualityGraders.Create("Relevance").Should().BeOfType<Microsoft.Extensions.AI.Evaluation.Quality.RelevanceEvaluator>();
        var unknown = () => QualityGraders.Create("taste");
        unknown.Should().Throw<ArgumentException>().WithMessage("*'taste' is not a grader*");
        var duplicate = () => new EvaluationSet("s", [new() { Id = "a", Input = "x" }, new() { Id = "a", Input = "y" }]);
        duplicate.Should().Throw<ArgumentException>();
    }
}

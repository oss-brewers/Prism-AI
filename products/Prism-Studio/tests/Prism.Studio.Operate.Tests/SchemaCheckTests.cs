using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Operate.Evaluation;
using Prism.Studio.Testing;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.5: the structure check of an answer against a schema, keyword by keyword, each fault at its path, and a keyword of the wrong kind left
/// unchecked rather than failing the grading; the rules' edge cases (an empty
/// answer, a pattern that takes too long, a run that ended in error, a source without a name); and the model grader's refusals: a grader Studio does
/// not know, a run without an answer, a verdict that is not JSON, a call that fails.</summary>
[Trait("Category", "Unit")]
public sealed class SchemaCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A schema, a value, and the fault it has (null when it matches).
    public static TheoryData<string, string, string?> Structures => new()
    {
        { "true", "7", null },
        { """{"type": "string"}""", "7", "$ is a number, not string." },
        { """{"type": "string"}""", "\"seven\"", null },
        { """{"type": ["string", "null"]}""", "null", null },
        { """{"type": ["string", "null"]}""", "true", "$ is a boolean, not string or null." },
        { """{"type": "array"}""", "{}", "$ is an object, not array." },
        { """{"type": "object"}""", "[]", "$ is an array, not object." },
        { """{"type": "integer"}""", "2", null },
        { """{"type": "integer"}""", "2.5", "$ is a number, not integer." },
        { """{"type": "number"}""", "2.5", null },
        { """{"type": "boolean"}""", "false", null },
        { """{"type": "null"}""", "\"x\"", "$ is a string, not null." },
        { """{"type": "boolean"}""", "null", "$ is null, not boolean." },
        { """{"type": "decimal"}""", "\"x\"", null },
        { """{"enum": ["open", "shipped"]}""", "\"lost\"", "$ is \"lost\", which is none of \"open\", \"shipped\"." },
        { """{"enum": ["open", "shipped"]}""", "\"open\"", null },
        { """{"type": "object", "properties": {"a": {}}, "additionalProperties": false}""", """{"a": 1, "b": 2}""", "$ has 'b', which the schema does not allow." },
        { """{"type": "object", "properties": {"a": {}}}""", """{"a": 1, "b": 2}""", null },
        { """{"type": "object", "required": ["id"], "properties": "none"}""", """{"x": 1}""", "$ has no 'id'." },
        { """{"type": "array", "minItems": 2}""", "[1]", "$ has 1 item(s), fewer than 2." },
        { """{"type": "array", "maxItems": 1}""", "[1, 2]", "$ has 2 item(s), more than 1." },
        { """{"type": "array", "items": {"type": "string"}}""", """["a", 2]""", "$[1] is a number, not string." },
        { """{"type": "array", "items": true}""", "[1]", null },
        { """{"type": "string", "minLength": 3}""", "\"ab\"", "$ has 2 character(s), fewer than 3." },
        { """{"type": "string", "maxLength": 3}""", "\"abcd\"", "$ has 4 character(s), more than 3." },
        { """{"type": "string", "pattern": "^\\d+$"}""", "\"12a\"", "$ does not match /^\\d+$/." },
        { """{"type": "string", "pattern": "^\\d+$"}""", "\"12\"", null },
        { """{"type": "string", "pattern": "("}""", "\"x\"", "$ could not be matched against /(/." },
        { """{"type": "number", "minimum": 1}""", "0.5", "$ is 0.5, less than 1." },
        { """{"type": "number", "maximum": 10}""", "11", "$ is 11, more than 10." },
        { """{"type": "number", "minimum": 1, "maximum": 10}""", "5", null },
        // A keyword whose value is not of its kind is not checked, as a keyword Studio does not know: it never stops the grading of a case.
        { """{"type": 5}""", "\"x\"", null },
        { """{"type": [5, "string"]}""", "7", null },
        { """{"type": "array", "minItems": "two", "maxItems": "one"}""", "[1, 2, 3]", null },
        { """{"type": "string", "minLength": "3", "maxLength": "1", "pattern": 5}""", "\"ab\"", null },
        { """{"type": "number", "minimum": "1", "maximum": "0"}""", "0.5", null },
        { """{"properties": {"order":{"properties": {"lines": {"type": "array", "items": {"type": "integer"}}}}}}""", """{"order": {"lines": [1, "two"]}}""", "$.order.lines[1] is a string, not integer." },
    };

    [Theory]
    [MemberData(nameof(Structures))]
    public void Each_keyword_of_the_schema_is_checked_at_its_path(string schema, string value, string? fault)
    {
        var faults = JsonSchemaCheck.Faults(JsonElement.Parse(schema), JsonElement.Parse(value));
        if (fault is null)
        {
            faults.Should().BeEmpty();
        }
        else
        {
            faults.Should().ContainSingle().Which.Should().Be(fault);
        }
    }

    [Fact]
    public void A_long_value_is_shown_cut_short_in_its_fault()
    {
        var value = JsonElement.Parse(JsonSerializer.Serialize(new string('x', 100)));
        var fault = JsonSchemaCheck.Faults(JsonElement.Parse("""{"const": "y"}"""), value).Should().ContainSingle().Subject;
        fault.Should().EndWith("…, not \"y\".").And.HaveLength("$ is ".Length + 60 + "…, not \"y\".".Length);
    }

    private static EvaluationObservation Run(string? output = "Done.") => new(new RunId("run_1"), "Completed") { EndReason = "Completed", Output = output };

    private static EvaluationCheck Check(string expect, EvaluationObservation run, string name) =>
        RuleGrader.Grade(Expectations.Read(JsonElement.Parse(expect)), run).Single(c => c.Name == name);

    [Fact]
    public void An_answer_that_is_empty_does_not_match_a_schema()
    {
        var check = Check("""{"output": {"schema": {"type": "object"}}}""", Run("   "), "Output schema");
        (check.Passed, check.Reason).Should().Be((false, "The run gave no answer to check against the schema."));
    }

    [Fact]
    public void An_answer_fenced_on_one_line_is_read_as_json()
    {
        var check = Check("""{"output": {"schema": {"type": "object", "required": ["order"]}}}""", Run("```{\"order\": 7}```"), "Output schema");
        check.Passed.Should().BeTrue(check.Reason);
    }

    [Fact]
    public void A_pattern_that_takes_too_long_fails_and_says_so()
    {
        var check = Check("""{"output": {"matches": "^(a+)+$"}}""", Run(new string('a', 40) + "!"), "Output matches");
        (check.Passed, check.Reason).Should().Be((false, "The pattern /^(a+)+$/ took too long to match."));
    }

    [Fact]
    public void A_long_answer_is_shown_shortened_in_what_differed()
    {
        var check = Check("""{"output": {"equals": "Short."}}""", Run(new string('z', 300)), "Output equals");
        check.Passed.Should().BeFalse();
        check.Reason.Should().Contain(new string('z', 200) + "…").And.NotContain(new string('z', 201));
    }

    [Fact]
    public void A_run_that_ended_in_error_names_its_code_and_message()
    {
        var run = new EvaluationObservation(new RunId("run_2"), "Failed") { ErrorCode = "run.model_failed", ErrorMessage = "The model refused." };
        var check = Check("{}", run, "End reason");
        (check.Passed, check.Reason).Should().Be((false, "Expected Completed; ended Failed (unknown): run.model_failed The model refused."));
        Check("{}", run with { ErrorMessage = null }, "End reason").Reason.Should().EndWith("ended Failed (unknown): run.model_failed.");
    }

    [Fact]
    public void A_run_that_called_no_tool_says_so()
    {
        var check = Check("""{"tools": {"called": ["find_order"]}}""", Run(), "Tools called");
        (check.Passed, check.Reason).Should().Be((false, "Expected 'find_order' to be called; no tool was called."));
        Check("""{"tools": {"order": ["find_order"]}}""", Run(), "Tool order").Passed.Should().BeFalse();
    }

    [Fact]
    public void A_citation_of_a_source_without_a_name_resolves_by_its_number()
    {
        var run = Run() with { Sources = [new EvaluationSource(1, [])], Cited = [1] };
        var check = Check("""{"citations": {"required": true}}""", run, "Citations resolve");
        (check.Passed, check.Reason).Should().Be((true, "1 citation(s), each to a known source."));
        Check("""{"citations": {"sources": ["doc-1"]}}""", run, "Citations resolve").Reason.Should().Be("Citations that do not resolve: [1].");
    }

    public static TheoryData<string?, string> Verdicts => new()
    {
        { null, "The grader's answer held no verdict." },
        { "{score: 5}", "The grader's answer was not the JSON verdict asked for." },
        { """{"score": "five"}""", "The grader's answer held no score from 1 to 5." },
        { """{"score": 0.4}""", "The grader's answer held no score from 1 to 5." },
    };

    [Theory]
    [MemberData(nameof(Verdicts))]
    public void A_verdict_that_cannot_be_read_is_not_graded(string? text, string reason)
    {
        var check = ModelGrader.Parse("relevance", text);
        (check.Passed, check.Reason, check.PromptVersion).Should().Be(((bool?)null, reason, ModelGrader.PromptVersion));
        check.Verdict.Should().Be(text);
    }

    [Fact]
    public void A_verdict_without_a_reason_says_so_and_a_long_one_is_kept_cut_short()
    {
        var plain = ModelGrader.Parse("fluency", "```\n{\"score\": 4.5}\n```");
        (plain.Passed, plain.Score, plain.Reason).Should().Be((true, 5, "Scored 5 of 5 (4 passes): The grader gave no reason."));

        var rambling = ModelGrader.Parse("fluency", "{\"score\": 3, \"reason\": \"" + new string('r', 2000) + "\"}");
        (rambling.Passed, rambling.Score).Should().Be((false, 3));
        rambling.Verdict.Should().HaveLength(1000);
    }

    [Fact]
    public async Task The_model_grader_refuses_a_grader_it_does_not_know_and_fails_a_run_without_an_answer()
    {
        var models = new FakeModelPlane { ChatClients = _ => new GraderTests.Scripted(() => """{"score": 5, "reason": "Fine."}""") };
        var grader = new ModelGrader(models);
        var by = new Principal(new WorkspaceId("acme"), "user:ada", PrincipalKind.User).WithPermissions(EvaluationWorker.Permissions);
        var item = new EvaluationCaseForm("c1", "Where is order 7?");

        var checks = await grader.GradeAsync(by, ["taste", "Relevance"], item, Run(), Ct);
        (checks[0].Passed, checks[0].Reason).Should().Be(((bool?)null, "'taste' is not a grader Studio knows."));
        checks[1].Passed.Should().BeTrue();
        models.ChatRequests.Should().ContainSingle("a grader Studio does not know asks no model");

        var silent = (await grader.GradeAsync(by, ["coherence"], item, Run(null), Ct)).Single();
        (silent.Passed, silent.Reason).Should().Be((false, "The run gave no answer to grade."));
        models.ChatRequests.Should().ContainSingle("a run without an answer is not sent to the model");
    }

    [Fact]
    public async Task A_grader_whose_client_throws_names_what_failed()
    {
        var grader = new ModelGrader(new FakeModelPlane { ChatClients = _ => new GraderTests.Scripted(() => throw new TimeoutException("slow")) });
        var by = new Principal(new WorkspaceId("acme"), "app:desk", PrincipalKind.App).WithPermissions(EvaluationWorker.Permissions);

        var check = (await grader.GradeAsync(by, ["fluency"], new EvaluationCaseForm("c1", "Hi."), Run(), Ct)).Single();

        (check.Passed, check.Reason).Should().Be(((bool?)null, "The grader's call failed (TimeoutException)."));
    }
}

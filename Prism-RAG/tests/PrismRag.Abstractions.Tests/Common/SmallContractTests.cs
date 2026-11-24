using PrismRag.Abstractions.Channels;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Security;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Common;

public sealed class ValidationOutcomeTests
{
    [Fact]
    public void Valid__has_no_issues()
    {
        ValidationOutcome.Valid.IsValid.Should().BeTrue();
        ValidationOutcome.Valid.Issues.Should().BeEmpty();
    }

    [Fact]
    public void Invalid__carries_its_issues()
    {
        var one = ValidationOutcome.Invalid("Root", "The folder does not exist.");
        var two = ValidationOutcome.Invalid(new ValidationIssue("a", "x"), new ValidationIssue("b", "y"));

        one.IsValid.Should().BeFalse();
        one.Issues.Should().ContainSingle().Which.Should().Be(new ValidationIssue("Root", "The folder does not exist."));
        two.Issues.Should().HaveCount(2);
    }

    [Fact]
    public void Invalid__without_an_issue__is_refused()
    {
        var none = () => ValidationOutcome.Invalid();
        var missing = () => ValidationOutcome.Invalid(null!);

        none.Should().Throw<ArgumentException>();
        missing.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Merge__joins_the_issues_of_both()
    {
        var merged = ValidationOutcome.Invalid("a", "x").Merge(ValidationOutcome.Valid).Merge(ValidationOutcome.Invalid("b", "y"));

        merged.Issues.Select(issue => issue.Field).Should().Equal("a", "b");
        ValidationOutcome.Valid.Merge(ValidationOutcome.Valid).IsValid.Should().BeTrue();
    }
}

public sealed class JsonSchemaDocumentTests
{
    [Fact]
    public void Parse__a_json_object__keeps_it()
    {
        var schema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"root":{"type":"string"}},"required":["root"]}""");

        schema.Root.GetProperty("properties").GetProperty("root").GetProperty("type").GetString().Should().Be("string");
        schema.ToString().Should().Contain("\"required\":[\"root\"]");
    }

    [Fact]
    public void Empty__accepts_an_object_without_properties()
    {
        JsonSchemaDocument.Empty.Root.GetProperty("type").GetString().Should().Be("object");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[1,2]")]
    [InlineData("\"text\"")]
    [InlineData(" ")]
    public void Parse__text_that_is_not_a_json_object__is_refused(string json)
    {
        var act = () => JsonSchemaDocument.Parse(json);

        act.Should().Throw<ArgumentException>();
    }
}

public sealed class SmallContractTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    [Fact]
    public void SecretScope__is_the_platform_or_one_workspace()
    {
        var empty = () => SecretScope.ForWorkspace(default);

        SecretScope.Platform.Workspace.Should().BeNull();
        SecretScope.ForWorkspace(_workspace).Workspace.Should().Be(_workspace);
        SecretScope.ForWorkspace(_workspace).Should().Be(SecretScope.ForWorkspace(_workspace));
        empty.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void SecretRef_and_LeaseToken__print_their_value_and_know_when_they_are_empty()
    {
        new SecretRef("sec_1").ToString().Should().Be("sec_1");
        new SecretRef("sec_1").IsEmpty.Should().BeFalse();
        default(SecretRef).IsEmpty.Should().BeTrue();
        default(SecretRef).ToString().Should().BeEmpty();
        new LeaseToken("t1").ToString().Should().Be("t1");
        new LeaseToken("t1").IsEmpty.Should().BeFalse();
        default(LeaseToken).IsEmpty.Should().BeTrue();
        default(LeaseToken).ToString().Should().BeEmpty();
    }

    [Fact]
    public void ScanVerdict__is_clean_or_names_the_threat()
    {
        var unnamed = () => ScanVerdict.Infected(" ");

        ScanVerdict.Clean.IsClean.Should().BeTrue();
        ScanVerdict.Infected("EICAR", "clam").Should().Be(new ScanVerdict(false, "EICAR", "clam"));
        unnamed.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void HealthReport__is_usable_unless_unhealthy()
    {
        HealthReport.Healthy.IsUsable.Should().BeTrue();
        HealthReport.Degraded("slow").Should().Match<HealthReport>(report => report.IsUsable && report.State == HealthState.Degraded && report.Description == "slow");
        HealthReport.Unhealthy("down").Should().Match<HealthReport>(report => !report.IsUsable && report.State == HealthState.Unhealthy);
    }

    [Fact]
    public void WebhookReply__has_the_usual_answers_ready()
    {
        WebhookReply.Accepted.StatusCode.Should().Be(200);
        WebhookReply.Unauthorized.StatusCode.Should().Be(401);
        WebhookReply.Text("challenge-token").Should().Be(new WebhookReply(200, "challenge-token", "text/plain"));
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, false, false)]
    [InlineData(0, true, false)]
    public void SandboxResult__succeeds_only_with_exit_code_zero_and_no_timeout(int exitCode, bool timedOut, bool expected)
    {
        var result = new SandboxResult(exitCode, "out", "err") { TimedOut = timedOut };

        result.Succeeded.Should().Be(expected);
    }

    [Fact]
    public void RetrievalContext__starts_with_the_question_as_its_query()
    {
        var context = new RetrievalContext(_workspace, "What grew?");

        context.Workspace.Should().Be(_workspace);
        context.Question.Should().Be("What grew?");
        context.Query.Should().Be("What grew?");
        context.Scope.Should().BeNull();
        context.Filter.Should().BeNull();
        context.QueryVector.IsEmpty.Should().BeTrue();
        context.Candidates.Should().BeEmpty();
        context.Items.Should().BeEmpty();
    }

    [Fact]
    public void RetrievalContext__a_step_can_change_the_working_state_but_not_the_question()
    {
        var context = new RetrievalContext(_workspace, "What grew?") { User = UserId.New() };

        context.Query = "revenue growth";
        context.QueryVector = new float[] { 0.5f };
        context.Items["expand.keywords"] = new[] { "revenue" };

        context.Question.Should().Be("What grew?");
        context.Query.Should().Be("revenue growth");
        context.QueryVector.Length.Should().Be(1);
        context.Items.Should().ContainKey("expand.keywords");
        context.User.Should().NotBeNull();
    }

    [Fact]
    public void RetrievalContext__no_workspace_or_no_question__is_refused()
    {
        var noWorkspace = () => new RetrievalContext(default, "q");
        var noQuestion = () => new RetrievalContext(_workspace, " ");

        noWorkspace.Should().Throw<ArgumentException>();
        noQuestion.Should().Throw<ArgumentException>();
    }
}
